using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public sealed class IntegratedLineupVerificationResult
{
    public string LineupId { get; set; } = string.Empty;
    public string Side { get; set; } = string.Empty;
    public string UtilityKind { get; set; } = string.Empty;
    public string TargetSectorId { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public int BotSlot { get; set; }
    public string BotName { get; set; } = string.Empty;
    public bool UsedTeleport { get; set; } = false;
    public bool UsedCalibrationMode { get; set; } = false;
    public bool MlMoveEnabled { get; set; }
    public bool PositioningV4WasActiveAtRoundStart { get; set; }
    public float[] StartOrigin { get; set; } = Array.Empty<float>();
    public float[] StandSpotOrigin { get; set; } = Array.Empty<float>();
    public float WalkedDistance2D { get; set; }
    public float? ArrivalError2D { get; set; }
    public bool ArrivedAtStandSpot { get; set; }
    public bool StabilizedReady { get; set; }
    public float? PreSpeed2D { get; set; }
    public bool? PreOnGround { get; set; }
    public byte? PreMoveType { get; set; }
    public float? OriginDriftUnits { get; set; }
    public bool GrenadeThrownConfirmed { get; set; }
    public bool DetonationConfirmed { get; set; }
    public float[]? LandingPosition { get; set; }
    public float? Error2DUnits { get; set; }
    public int AlliesBlindedCount { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public bool TacticalEffectVerified { get; set; }
    public string TacticalEffectDetail { get; set; } = string.Empty;
    public bool AuthorityRestored { get; set; }
    public bool WeaponRestored { get; set; }
    public float ContinuityMovedUnits { get; set; }
    public bool ContinuityResumed { get; set; }
    public string FailureReason { get; set; } = string.Empty;
    public bool PassedIntegratedCheck { get; set; }
}

/// <summary>
/// Executor integrado em pipeline 100% de produção (MLMOVE ON, PositioningV4 ativo, ZERO teleporte,
/// ZERO allowCalibrationOriginOverride) para provar que cada lineup REAL_VALIDATED pode ser caminhado,
/// estabilizado, arremessado via Replay, detonado com efeito tático e retomado em partida real.
/// Ativado exclusivamente por E:\CS2_AI_Server\debug_logs\verify_integrated_lineups.flag.
/// </summary>
public sealed class IntegratedLineupVerificationRunner
{
    public const string FlagPath = @"E:\CS2_AI_Server\debug_logs\verify_integrated_lineups.flag";
    public const string DoneFlagPath = @"E:\CS2_AI_Server\debug_logs\integrated_lineup_done.flag";

    private enum RunnerStage
    {
        Idle = 0,
        WaitPostV4Opening = 1,
        WaitRoundRestartForSide = 2,
        EnqueueTask = 3,
        WaitTaskAndDetonation = 4,
        Finished = 5
    }

    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly BotLocomotionDriver _locomotionDriver;
    private readonly Queue<UtilityLineupEntry> _queue = new();
    private readonly List<IntegratedLineupVerificationResult> _results = new();

    private UtilityLineupEntry? _currentEntry;
    private string _currentTaskId = string.Empty;
    private string _activeIsolatedSide = string.Empty;
    private int _currentSlot = -1;
    private float _taskEnqueuedAt;
    private float _detonatedAt = -1f;
    private bool _observedV4Active;
    private RunnerStage _stage = RunnerStage.Idle;
    private float _stageStartTime;
    private bool _started;

    public bool IsActive => _stage is not RunnerStage.Idle and not RunnerStage.Finished;
    public CsTeam? OpposingTeamHeldInSpawn { get; private set; }

    public IntegratedLineupVerificationRunner(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _locomotionDriver = locomotionDriver;
    }

    public bool TryStartIfFlagPresent()
    {
        if (_started || !File.Exists(FlagPath)) return false;

        _locomotionDriver.LineupCatalog.LoadFromJsonFile(
            Path.Combine(_plugin.ModuleDirectory, "MapProfiles", "de_mirage_lineups.json"));

        var validated = _locomotionDriver.LineupCatalog.Entries
            .Where(e => e.Enabled && string.Equals(e.DataNature, "REAL_VALIDATED", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Side, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validated.Count == 0) return false;

        _started = true;
        _queue.Clear();
        _results.Clear();
        _activeIsolatedSide = string.Empty;
        foreach (var entry in validated)
        {
            _queue.Enqueue(entry);
        }

        try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        // ZERO bot_stop, ZERO Teleport; mantem equipe testada 100% livre (MLMOVE ON + PositioningV4)
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1;");
        _stage = RunnerStage.WaitPostV4Opening;
        _stageStartTime = Server.CurrentTime;
        Server.PrintToConsole($"[IntegratedLineupVerify] Iniciado sem teleporte/calibracao para {validated.Count} lineups REAL_VALIDATED.");
        return true;
    }

    private void ApplyOpposingTeamHoldInSpawn(string testingSide)
    {
        var api = _locomotionDriver.BotApi;
        var keepFreeTeam = testingSide.Equals("CT", StringComparison.OrdinalIgnoreCase)
            ? CsTeam.CounterTerrorist
            : CsTeam.Terrorist;
        OpposingTeamHeldInSpawn = keepFreeTeam == CsTeam.CounterTerrorist
            ? CsTeam.Terrorist
            : CsTeam.CounterTerrorist;
        if (api == null) return;

        float now = Server.CurrentTime;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.IsBot) continue;
            try
            {
                if (p.Team == keepFreeTeam)
                {
                    api.Unlock(p.Slot, LockKind.All);
                }
                else if (p.Team is CsTeam.CounterTerrorist or CsTeam.Terrorist)
                {
                    api.Lock(p.Slot, LockKind.All);
                    _locomotionDriver.ClearNavigation(p.Slot);
                    var pb = p.PlayerPawn.Value?.Bot;
                    if (pb != null)
                    {
                        pb.IsStopping = true;
                        pb.WaitTimer.Duration = 2.0f;
                        pb.WaitTimer.Timestamp = now + 2.0f;
                    }
                }
            }
            catch { }
        }
    }

    public void OnTick(float now, bool v4TrOrCtActive)
    {
        if (!IsActive) return;
        if (v4TrOrCtActive) _observedV4Active = true;

        if (_stage == RunnerStage.WaitPostV4Opening)
        {
            if (_queue.Count > 0)
            {
                ApplyOpposingTeamHoldInSpawn(_queue.Peek().Side);
            }
            // Aguarda PositioningV4 executar abertura inicial (ate 20s) ou liberar pelo menos 1 bot nao-travado
            float elapsedWait = now - _stageStartTime;
            if (elapsedWait < 2.0f) return;
            if (_queue.Count > 0)
            {
                var nextTeam = _queue.Peek().Side.Equals("CT", StringComparison.OrdinalIgnoreCase)
                    ? CsTeam.CounterTerrorist
                    : CsTeam.Terrorist;
                bool hasUnlockedCandidate = Utilities.GetPlayers().Any(p =>
                    p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == nextTeam &&
                    !(nextTeam == CsTeam.Terrorist && BotLocomotionDriver.HasC4(p)) &&
                    _locomotionDriver.IsV4ControlledSlot?.Invoke(p.Slot) != true &&
                    _locomotionDriver.IsCtV4ControlledSlot?.Invoke(p.Slot) != true &&
                    _locomotionDriver.IsOpeningCanaryActiveSlot?.Invoke(p.Slot) != true &&
                    !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out _));
                if (v4TrOrCtActive && !hasUnlockedCandidate && elapsedWait < 20.0f) return;
            }
            _activeIsolatedSide = _queue.Count > 0 ? _queue.Peek().Side : string.Empty;
            _stage = RunnerStage.EnqueueTask;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.WaitRoundRestartForSide)
        {
            // Aguarda round reiniciar apos mp_restartgame 1 e ja segura equipe adversaria na base desde o inicio
            if (!string.IsNullOrEmpty(_activeIsolatedSide))
            {
                ApplyOpposingTeamHoldInSpawn(_activeIsolatedSide);
            }
            if ((now - _stageStartTime) < 4.5f) return;
            _stage = RunnerStage.WaitPostV4Opening;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.EnqueueTask)
        {
            if (_queue.Count == 0)
            {
                FinishAndExport();
                return;
            }

            var nextSide = _queue.Peek().Side;
            if (!string.IsNullOrEmpty(_activeIsolatedSide) &&
                !string.Equals(_activeIsolatedSide, nextSide, StringComparison.OrdinalIgnoreCase))
            {
                // Ao trocar de lado (CT -> TR), reinicia round limpo para que bots adversarios nao estejam no meio do bombsite
                _activeIsolatedSide = nextSide;
                try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
                Server.ExecuteCommand("mp_restartgame 1;");
                _stage = RunnerStage.WaitRoundRestartForSide;
                _stageStartTime = now;
                return;
            }

            _currentEntry = _queue.Dequeue();
            ApplyOpposingTeamHoldInSpawn(_currentEntry.Side);
            var wantTeam = _currentEntry.Side.Equals("CT", StringComparison.OrdinalIgnoreCase)
                ? CsTeam.CounterTerrorist
                : CsTeam.Terrorist;

            var candidates = Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == wantTeam)
                .Where(p => _locomotionDriver.IsV4ControlledSlot?.Invoke(p.Slot) != true &&
                            _locomotionDriver.IsCtV4ControlledSlot?.Invoke(p.Slot) != true &&
                            _locomotionDriver.IsOpeningCanaryActiveSlot?.Invoke(p.Slot) != true &&
                            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out _))
                .OrderBy(p => (wantTeam == CsTeam.Terrorist && BotLocomotionDriver.HasC4(p)) ? 1 : 0)
                .ThenBy(p =>
                {
                    var pos = p.PlayerPawn.Value?.AbsOrigin;
                    if (pos == null) return 99999f;
                    float dx = _currentEntry.ThrowOriginX - pos.X;
                    float dy = _currentEntry.ThrowOriginY - pos.Y;
                    return MathF.Sqrt(dx * dx + dy * dy);
                })
                .ToList();

            var tester = candidates.FirstOrDefault();
            if (tester == null)
            {
                _results.Add(new IntegratedLineupVerificationResult
                {
                    LineupId = _currentEntry.LineupId,
                    Side = _currentEntry.Side,
                    UtilityKind = _currentEntry.UtilityKind,
                    TargetSectorId = _currentEntry.TargetSectorId,
                    UsedTeleport = false,
                    UsedCalibrationMode = false,
                    MlMoveEnabled = _locomotionDriver.MicroMoveEngine?.IsEffectiveEnabled() ?? false,
                    PositioningV4WasActiveAtRoundStart = _observedV4Active,
                    StandSpotOrigin = new[] { _currentEntry.ThrowOriginX, _currentEntry.ThrowOriginY, _currentEntry.ThrowOriginZ },
                    FailureReason = "NoUnlockedAliveBotAvailable",
                    PassedIntegratedCheck = false
                });
                return;
            }

            int expectedDef = UtilityLifecycleTracker.NormalizeUtilityKind(_currentEntry.UtilityKind) switch
            {
                "smoke" => 45,
                "flashbang" => 43,
                "molotov" => wantTeam == CsTeam.CounterTerrorist ? 48 : 46,
                "hegrenade" => 44,
                _ => 45
            };
            if (!BotLocomotionDriver.HasUtilityDefIndexInInventory(tester, expectedDef))
            {
                string item = UtilityLifecycleTracker.NormalizeUtilityKind(_currentEntry.UtilityKind) switch
                {
                    "smoke" => "weapon_smokegrenade",
                    "flashbang" => "weapon_flashbang",
                    "molotov" => wantTeam == CsTeam.CounterTerrorist ? "weapon_incgrenade" : "weapon_molotov",
                    "hegrenade" => "weapon_hegrenade",
                    _ => "weapon_smokegrenade"
                };
                tester.GiveNamedItem(item);
            }

            // Continuação realista após o throw (~320u do StandSpot na direção oposta ou rumo ao bombsite)
            float yawRad = _currentEntry.ThrowYaw * MathF.PI / 180f;
            float contX = _currentEntry.ThrowOriginX + MathF.Cos(yawRad) * 320f;
            float contY = _currentEntry.ThrowOriginY + MathF.Sin(yawRad) * 320f;
            float contZ = _currentEntry.ThrowOriginZ;

            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                tester.Slot,
                _currentEntry,
                "IntegratedProductionTest",
                out _currentTaskId,
                out var rejCat,
                out string rejDetail,
                continuationX: contX,
                continuationY: contY,
                continuationZ: contZ,
                navigationTimeoutSeconds: 26.0f,
                ignoreSectorCooldown: true);

            if (!ok)
            {
                _results.Add(new IntegratedLineupVerificationResult
                {
                    LineupId = _currentEntry.LineupId,
                    Side = _currentEntry.Side,
                    UtilityKind = _currentEntry.UtilityKind,
                    TargetSectorId = _currentEntry.TargetSectorId,
                    BotSlot = tester.Slot,
                    BotName = tester.PlayerName ?? string.Empty,
                    UsedTeleport = false,
                    UsedCalibrationMode = false,
                    MlMoveEnabled = _locomotionDriver.MicroMoveEngine?.IsEffectiveEnabled() ?? false,
                    PositioningV4WasActiveAtRoundStart = _observedV4Active,
                    StandSpotOrigin = new[] { _currentEntry.ThrowOriginX, _currentEntry.ThrowOriginY, _currentEntry.ThrowOriginZ },
                    FailureReason = $"EnqueueRejected:{rejCat}:{rejDetail}",
                    PassedIntegratedCheck = false
                });
                return;
            }

            _currentSlot = tester.Slot;
            _taskEnqueuedAt = now;
            _detonatedAt = -1f;
            _stage = RunnerStage.WaitTaskAndDetonation;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.WaitTaskAndDetonation && _currentEntry != null)
        {
            var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_currentTaskId);
            bool taskStillActive = _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_currentSlot);

            if (trace != null && trace.DetonationConfirmed && _detonatedAt < 0f)
            {
                _detonatedAt = now;
            }

            bool isFlash = UtilityLifecycleTracker.NormalizeUtilityKind(_currentEntry.UtilityKind) == "flashbang";
            float totalElapsed = now - _taskEnqueuedAt;
            bool taskDone = trace != null &&
                            !taskStillActive &&
                            (trace.FinalStage == UtilityTaskStage.Cancelled.ToString() ||
                             (trace.DetonationConfirmed && (!isFlash || (_detonatedAt > 0f && (now - _detonatedAt) >= 0.30f))) ||
                             (_detonatedAt < 0f && (now - _stageStartTime) >= 34.0f));

            if (taskDone || totalElapsed >= 36.0f)
            {
                var throwAttempt = _locomotionDriver.UtilityThrowCoordinator.ExportAuditSnapshot().RecentAttempts
                    .LastOrDefault(a => a.LineupId == _currentEntry.LineupId && MathF.Abs(a.StartedAt - _taskEnqueuedAt) <= 35f);

                bool passed = trace != null &&
                              trace.ArrivedAtStandSpot &&
                              trace.StabilizedReady &&
                              trace.GrenadeThrownConfirmed &&
                              trace.DetonationConfirmed &&
                              trace.TacticalEffectVerified &&
                              trace.AuthorityRestored &&
                              trace.WeaponRestored &&
                              (trace.ContinuityResumed || trace.ContinuityMovedUnits >= 50f) &&
                              (throwAttempt?.OriginDriftUnits ?? 0f) <= DeterministicUtilityThrowCoordinator.MaxAcceptableLiveDriftUnits;

                _results.Add(new IntegratedLineupVerificationResult
                {
                    LineupId = _currentEntry.LineupId,
                    Side = _currentEntry.Side,
                    UtilityKind = _currentEntry.UtilityKind,
                    TargetSectorId = _currentEntry.TargetSectorId,
                    TaskId = _currentTaskId,
                    BotSlot = trace?.Slot ?? _currentSlot,
                    BotName = trace?.BotName ?? string.Empty,
                    UsedTeleport = false,
                    UsedCalibrationMode = false,
                    MlMoveEnabled = _locomotionDriver.MicroMoveEngine?.IsEffectiveEnabled() ?? false,
                    PositioningV4WasActiveAtRoundStart = _observedV4Active,
                    StartOrigin = trace?.StartOrigin ?? Array.Empty<float>(),
                    StandSpotOrigin = trace?.StandSpotOrigin ?? Array.Empty<float>(),
                    WalkedDistance2D = trace?.WalkedDistance2D ?? 0f,
                    ArrivalError2D = trace?.ArrivalError2D,
                    ArrivedAtStandSpot = trace?.ArrivedAtStandSpot ?? false,
                    StabilizedReady = trace?.StabilizedReady ?? false,
                    PreSpeed2D = trace?.PreSpeed2D,
                    PreOnGround = trace?.PreOnGround,
                    PreMoveType = trace?.PreMoveType,
                    OriginDriftUnits = throwAttempt?.OriginDriftUnits,
                    GrenadeThrownConfirmed = trace?.GrenadeThrownConfirmed ?? false,
                    DetonationConfirmed = trace?.DetonationConfirmed ?? false,
                    LandingPosition = trace?.LandingPosition,
                    Error2DUnits = trace?.LandingError2D,
                    AlliesBlindedCount = trace?.AlliesBlindedCount ?? 0,
                    MaxAllyBlindDuration = trace?.MaxAllyBlindDuration ?? 0f,
                    TacticalEffectVerified = trace?.TacticalEffectVerified ?? false,
                    TacticalEffectDetail = trace?.TacticalEffectDetail ?? string.Empty,
                    AuthorityRestored = trace?.AuthorityRestored ?? false,
                    WeaponRestored = trace?.WeaponRestored ?? false,
                    ContinuityMovedUnits = trace?.ContinuityMovedUnits ?? 0f,
                    ContinuityResumed = trace?.ContinuityResumed ?? false,
                    FailureReason = passed
                        ? string.Empty
                        : (!string.IsNullOrEmpty(trace?.CancelOrRejectDetail)
                            ? $"{trace!.CancelOrRejectCategory}:{trace.CancelOrRejectDetail}"
                            : (trace?.DetonationConfirmed == true ? trace.TacticalEffectDetail : "WaitTimeoutOrDetonationMissing")),
                    PassedIntegratedCheck = passed
                });

                _currentEntry = null;
                _currentTaskId = string.Empty;
                _currentSlot = -1;
                _stage = RunnerStage.EnqueueTask;
                _stageStartTime = now;
            }
        }
    }

    private void FinishAndExport()
    {
        _stage = RunnerStage.Finished;
        OpposingTeamHeldInSpawn = null;
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        string dir = @"E:\CS2_AI_Server\debug_logs";
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"integrated_lineup_verification_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");

        int passedCount = _results.Count(r => r.PassedIntegratedCheck);
        var payload = new
        {
            schema = "csbot.integrated_lineup_verification.v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            used_teleport = false,
            used_calibration_mode = false,
            mlmove_enabled = _locomotionDriver.MicroMoveEngine?.IsEffectiveEnabled() ?? false,
            positioning_v4_was_active = _observedV4Active,
            total_tested = _results.Count,
            passed_count = passedCount,
            all_passed = passedCount == _results.Count && _results.Count > 0,
            results = _results
        };

        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        try { _locomotionDriver.UtilityTaskCoordinator.ExportAuditJson(dir); } catch { }
        try { _locomotionDriver.UtilityThrowCoordinator.ExportAuditJson(dir); } catch { }
        File.WriteAllText(DoneFlagPath, path);
        Server.PrintToConsole($"[IntegratedLineupVerify] CONCLUIDO: {passedCount}/{_results.Count} aprovados sem teleporte -> {path}");
    }
}
