using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public sealed class LineupCalibrationAttemptResult
{
    public string LineupId { get; set; } = string.Empty;
    public int Attempt { get; set; }
    public string Side { get; set; } = string.Empty;
    public string UtilityKind { get; set; } = string.Empty;
    public string TargetSectorId { get; set; } = string.Empty;
    public float[] ConfiguredOrigin { get; set; } = Array.Empty<float>();
    public float[] EffectiveOrigin { get; set; } = Array.Empty<float>();
    public float ThrowYaw { get; set; }
    public float ThrowPitch { get; set; }
    public string ThrowType { get; set; } = "STAND";
    public int ExpectedDefIndex { get; set; }
    public int? ActiveWeaponDefBeforeThrow { get; set; }
    public int BotApiActiveWeaponDefBefore { get; set; } = -1;
    public bool WeaponEquippedConfirmed { get; set; }
    public bool ReplayStarted { get; set; }
    public string ReplayFailureReason { get; set; } = string.Empty;
    public bool GrenadeThrownConfirmed { get; set; }
    public string ThrownWeaponName { get; set; } = string.Empty;
    public float ThrowLatencyMs { get; set; } = -1f;
    public float? ThrownAtServerTime { get; set; }
    public float? DetonatedAtServerTime { get; set; }
    public float? ObservedFuseSeconds { get; set; }
    public bool DetonationConfirmed { get; set; }
    public float[]? LandingPosition { get; set; }
    public float[] TargetPosition { get; set; } = Array.Empty<float>();
    public float? Error2DUnits { get; set; }
    public float? Error3DUnits { get; set; }
    public float? LandingDeltaZ { get; set; }
    public float? DistanceFromThrower2D { get; set; }
    public int AlliesBlindedCount { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public float[]? PreOrigin { get; set; }
    public float[]? PostOrigin { get; set; }
    public float? OriginDriftUnits { get; set; }
    public byte PreMoveType { get; set; }
    public byte PostMoveType { get; set; }
    public uint PreFlags { get; set; }
    public uint PostFlags { get; set; }
    public bool IsReplayingAfterStop { get; set; }
    public bool TacticalEffectVerified { get; set; }
    public string TacticalEffectDetail { get; set; } = string.Empty;
    public string CancelReason { get; set; } = string.Empty;
}

/// <summary>
/// Executor determinístico in-engine para calibração real dos lineups de utilitárias (Stages 2 & 3).
/// Utiliza exclusivamente o mesmo DeterministicUtilityThrowCoordinator de produção sob bot_stop=0,
/// isolando os demais bots com LockKind.All e testando efeito tático real (smoke/molotov/flash + EventPlayerBlind).
/// Ativado exclusivamente quando existe E:\CS2_AI_Server\debug_logs\calibrate_lineups.flag.
/// </summary>
public sealed class UtilityLineupCalibrationRunner
{
    public const string FlagPath = @"E:\CS2_AI_Server\debug_logs\calibrate_lineups.flag";
    public const string DoneFlagPath = @"E:\CS2_AI_Server\debug_logs\lineup_calibration_done.flag";

    public const float FlashBlindSettleWindowSeconds = 0.25f;

    private enum RunnerStage
    {
        Idle = 0,
        WarmupWeaponCache = 1,
        PrepareThrow = 2,
        WaitSettleAndStartReplay = 3,
        WaitDetonation = 4,
        Finished = 5
    }

    private sealed record CalibrationJob(UtilityLineupEntry Entry, int Attempt);

    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly BotLocomotionDriver _locomotionDriver;

    private readonly Queue<CalibrationJob> _jobs = new();
    private readonly List<LineupCalibrationAttemptResult> _results = new();
    private CalibrationJob? _currentJob;
    private LineupCalibrationAttemptResult? _currentResult;
    private RunnerStage _stage = RunnerStage.Idle;
    private int _testerSlot = -1;
    private int _allyObserverSlot = -1;
    private string _currentReservationId = string.Empty;
    private float _stageStartTime;
    private float _detonationObservedAt = -1f;
    private LineupTargetReference? _lastDetTargetRef;
    private float _lastDetX;
    private float _lastDetY;
    private float _lastDetZ;
    private float _lastDetErr2D;
    private float _lastDetDz;
    private float _lastDetDistThrower2D;
    private float _lastFireStartTime = -999f;
    private float _lastFireX;
    private float _lastFireY;
    private bool _retriedGiveInAttempt;
    private bool _started;

    public bool IsActive => _stage != RunnerStage.Idle && _stage != RunnerStage.Finished;

    public UtilityLineupCalibrationRunner(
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
        var entries = _locomotionDriver.LineupCatalog.Entries.ToList();
        if (entries.Count == 0) return false;

        try
        {
            string filterRaw = File.ReadAllText(FlagPath).Trim();
            if (!string.IsNullOrWhiteSpace(filterRaw) && !string.Equals(filterRaw, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                var ids = filterRaw
                    .Split(new[] { ',', ';', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var filtered = entries.Where(e => ids.Contains(e.LineupId)).ToList();
                if (filtered.Count > 0) entries = filtered;
            }
        }
        catch { }

        _started = true;
        _jobs.Clear();
        _results.Clear();
        foreach (var e in entries)
        {
            _jobs.Enqueue(new CalibrationJob(e, 1));
            _jobs.Enqueue(new CalibrationJob(e, 2));
        }

        try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartCalibration");

        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1;");
        _stage = RunnerStage.WarmupWeaponCache;
        _stageStartTime = Server.CurrentTime;
        Server.PrintToConsole($"[LineupCalibration] Iniciado (Replay Deterministico bot_stop=0) com {_jobs.Count} lancamentos ({entries.Count} lineups x 2 tentativas).");
        return true;
    }

    public void OnTick(float now)
    {
        if (!IsActive) return;

        if (_stage == RunnerStage.WarmupWeaponCache)
        {
            if (now - _stageStartTime < 0.45f) return;
            _stage = RunnerStage.PrepareThrow;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.PrepareThrow)
        {
            if (_jobs.Count == 0)
            {
                FinishAndExport();
                return;
            }

            _locomotionDriver.UtilityThrowCoordinator.CancelAll("NextCalibrationJob");
            _currentJob = _jobs.Dequeue();
            var entry = _currentJob.Entry;
            var bot = SelectTesterBot(entry.Side);
            if (bot == null || bot.PlayerPawn.Value == null)
            {
                _results.Add(new LineupCalibrationAttemptResult
                {
                    LineupId = entry.LineupId,
                    Attempt = _currentJob.Attempt,
                    Side = entry.Side,
                    UtilityKind = entry.UtilityKind,
                    TargetSectorId = entry.TargetSectorId,
                    CancelReason = "NoAliveTesterBot"
                });
                return;
            }

            _testerSlot = bot.Slot;
            _allyObserverSlot = -1;
            _detonationObservedAt = -1f;
            _lastDetTargetRef = null;
            _retriedGiveInAttempt = false;
            _currentReservationId = $"calib_{entry.LineupId}_{_currentJob.Attempt}_{Server.TickCount}";

            var pawn = bot.PlayerPawn.Value;
            var targetRef = ResolveTarget(entry);
            int expectedDef = ResolveDefIndex(entry.UtilityKind, entry.Side);
            string giveWeapon = ResolveGiveWeaponName(entry.UtilityKind, entry.Side);
            var api = _locomotionDriver.BotApi;

            _currentResult = new LineupCalibrationAttemptResult
            {
                LineupId = entry.LineupId,
                Attempt = _currentJob.Attempt,
                Side = entry.Side,
                UtilityKind = entry.UtilityKind,
                TargetSectorId = entry.TargetSectorId,
                ConfiguredOrigin = new[] { entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ },
                ThrowYaw = entry.ThrowYaw,
                ThrowPitch = entry.ThrowPitch,
                ThrowType = entry.ThrowType,
                ExpectedDefIndex = expectedDef,
                TargetPosition = new[] { targetRef.TargetX, targetRef.TargetY, targetRef.TargetZ }
            };

            string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(entry.UtilityKind);
            UtilityLineupTacticalEvaluator.MirageFlashObservers.TryGetValue(entry.LineupId, out var flashObs);
            if (normKind == "flashbang" && flashObs == null)
            {
                flashObs = new FlashAllyObserverReference(
                    entry.ThrowOriginX + MathF.Cos(entry.ThrowYaw * MathF.PI / 180f) * 140f,
                    entry.ThrowOriginY + MathF.Sin(entry.ThrowYaw * MathF.PI / 180f) * 140f,
                    entry.ThrowOriginZ,
                    entry.ThrowYaw,
                    0f);
            }

            // Isola todos os outros bots com LockKind.All sem bot_stop global
            foreach (var other in Utilities.GetPlayers())
            {
                if (other == null || !other.IsValid || !other.IsBot || !other.PawnIsAlive || other.Slot == bot.Slot) continue;
                var op = other.PlayerPawn.Value;
                if (op == null) continue;

                try { api?.Lock(other.Slot, LockKind.All); } catch { }
                if (normKind == "flashbang" && flashObs != null && _allyObserverSlot < 0 && other.Team == bot.Team)
                {
                    _allyObserverSlot = other.Slot;
                    op.Teleport(new Vector(flashObs.X, flashObs.Y, flashObs.Z), new QAngle(flashObs.Pitch, flashObs.Yaw, 0f), new Vector(0f, 0f, 0f));
                }
                else
                {
                    op.Teleport(new Vector(1200f, -3200f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                }
            }

            // Libera tester para que CCSBot mantenha WeaponServices ativo e remove outras granadas para evitar ammo_grenade_limit_total=4
            try { api?.Unlock(bot.Slot, LockKind.All); } catch { }
            EnsureOnlyTargetGrenadeInInventory(bot, expectedDef, giveWeapon);

            pawn.Teleport(
                new Vector(entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ),
                new QAngle(entry.ThrowPitch, entry.ThrowYaw, 0f),
                new Vector(0f, 0f, 0f));

            _stage = RunnerStage.WaitSettleAndStartReplay;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.WaitSettleAndStartReplay && _currentJob != null && _currentResult != null)
        {
            var bot = Utilities.GetPlayerFromSlot(_testerSlot);
            var pawn = bot?.PlayerPawn.Value;
            var entry = _currentJob.Entry;
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive || pawn?.AbsOrigin == null)
            {
                _currentResult.CancelReason = "TesterBotInvalidBeforeStartReplay";
                _results.Add(_currentResult);
                _stage = RunnerStage.PrepareThrow;
                _stageStartTime = now;
                return;
            }

            // Pequena janela para o bot assentar no chão (FL_ONGROUND) após o Teleport único, e aguardar fogo anterior expirar se próximo
            float elapsedSettle = now - _stageStartTime;
            bool nearRecentFire = (_lastFireStartTime > 0f) && (now - _lastFireStartTime) < 7.4f &&
                MathF.Sqrt((entry.ThrowOriginX - _lastFireX) * (entry.ThrowOriginX - _lastFireX) +
                           (entry.ThrowOriginY - _lastFireY) * (entry.ThrowOriginY - _lastFireY)) <= 260.0f;
            if (nearRecentFire) return;

            bool hasExpectedNow = BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, _currentResult.ExpectedDefIndex);
            if (!hasExpectedNow)
            {
                if (!_retriedGiveInAttempt && elapsedSettle >= 0.15f)
                {
                    _retriedGiveInAttempt = true;
                    EnsureOnlyTargetGrenadeInInventory(bot, _currentResult.ExpectedDefIndex, ResolveGiveWeaponName(entry.UtilityKind, entry.Side));
                    return;
                }
                if (elapsedSettle < 0.75f)
                {
                    return;
                }
            }

            bool onGround = (pawn.Flags & 1u) != 0u;
            var vel = pawn.AbsVelocity;
            float speed2D = vel != null ? MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0f;
            if (elapsedSettle < 0.12f || ((!onGround || speed2D > 12.0f) && elapsedSettle < 0.45f))
            {
                return;
            }

            _currentResult.EffectiveOrigin = new[]
            {
                MathF.Round(pawn.AbsOrigin.X, 1),
                MathF.Round(pawn.AbsOrigin.Y, 1),
                MathF.Round(pawn.AbsOrigin.Z, 1)
            };

            var api = _locomotionDriver.BotApi;
            int? activeDef = null;
            try { activeDef = pawn.WeaponServices?.ActiveWeapon.Value?.AttributeManager.Item.ItemDefinitionIndex; } catch { }
            _currentResult.ActiveWeaponDefBeforeThrow = activeDef;
            if (api != null)
            {
                try { _currentResult.BotApiActiveWeaponDefBefore = api.BotActiveWeaponDef(bot.Slot); } catch { }
            }

            var originVec = new Vector(entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ);
            bool startedReplay = _locomotionDriver.UtilityThrowCoordinator.TryStartThrow(
                bot.Slot,
                _currentResult.ExpectedDefIndex,
                entry.ThrowPitch,
                entry.ThrowYaw,
                entry.ThrowType,
                _currentReservationId,
                entry.LineupId,
                allowCalibrationOriginOverride: true,
                overrideOrigin: originVec,
                out string failReason);

            _currentResult.ReplayStarted = startedReplay;
            _currentResult.ReplayFailureReason = failReason;
            _currentResult.WeaponEquippedConfirmed = BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, _currentResult.ExpectedDefIndex);

            if (!startedReplay)
            {
                _currentResult.CancelReason = string.IsNullOrEmpty(failReason) ? "StartReplayFailed" : failReason;
                _results.Add(_currentResult);
                _currentJob = null;
                _currentResult = null;
                _stage = RunnerStage.PrepareThrow;
                _stageStartTime = now;
                return;
            }

            _stage = RunnerStage.WaitDetonation;
            _stageStartTime = now;
            return;
        }

        if (_stage == RunnerStage.WaitDetonation && _currentJob != null && _currentResult != null)
        {
            string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(_currentJob.Entry.UtilityKind);
            float waitLimit = normKind == "smoke" ? 7.5f : 5.0f;
            bool isFlash = normKind == "flashbang";
            bool detonationSettled = _currentResult.DetonationConfirmed &&
                (!isFlash || (_detonationObservedAt > 0f && (now - _detonationObservedAt) >= FlashBlindSettleWindowSeconds));
            bool throwFinishedNoRelease =
                !_currentResult.GrenadeThrownConfirmed &&
                !_locomotionDriver.UtilityThrowCoordinator.IsSlotActive(_testerSlot) &&
                (now - _stageStartTime) >= 0.30f;

            if (detonationSettled || throwFinishedNoRelease || (now - _stageStartTime) >= waitLimit)
            {
                // Reavalia garantia de efeito tático no fechamento da tentativa (refletindo todos EventPlayerBlind recebidos na janela)
                if (_currentResult.DetonationConfirmed && _lastDetTargetRef != null)
                {
                    EvaluateTacticalEffect(
                        normKind,
                        _lastDetX, _lastDetY, _lastDetZ,
                        _lastDetErr2D, _lastDetDz, _lastDetDistThrower2D,
                        _lastDetTargetRef,
                        _currentResult);
                }
                // Copia auditoria física gerada pelo coordenador
                var audit = _locomotionDriver.UtilityThrowCoordinator.ExportAuditSnapshot().RecentAttempts
                    .LastOrDefault(a => a.ReservationId == _currentReservationId);
                if (audit != null)
                {
                    _currentResult.PreOrigin = audit.PreOrigin;
                    _currentResult.PostOrigin = audit.PostOrigin;
                    _currentResult.OriginDriftUnits = audit.OriginDriftUnits;
                    _currentResult.PreMoveType = audit.PreMoveType;
                    _currentResult.PostMoveType = audit.PostMoveType;
                    _currentResult.PreFlags = audit.PreFlags;
                    _currentResult.PostFlags = audit.PostFlags;
                    _currentResult.IsReplayingAfterStop = audit.IsReplayingAfterStop;
                    _currentResult.ThrowLatencyMs = audit.ThrowLatencyMs;
                }

                if (!_currentResult.DetonationConfirmed)
                {
                    _currentResult.CancelReason = _currentResult.GrenadeThrownConfirmed
                        ? "DetonationTimeoutAfterThrow"
                        : (audit != null ? audit.Outcome : "GrenadeThrowNotConfirmed");
                }

                _results.Add(_currentResult);
                _currentJob = null;
                _currentResult = null;
                _stage = RunnerStage.PrepareThrow;
                _stageStartTime = now;
            }
        }
    }

    public void OnGrenadeThrown(int slot, string weaponName)
    {
        if (!IsActive || _stage != RunnerStage.WaitDetonation || _currentResult == null) return;
        if (slot != _testerSlot) return;
        _currentResult.GrenadeThrownConfirmed = true;
        _currentResult.ThrownWeaponName = weaponName;
        _currentResult.ThrownAtServerTime = MathF.Round(Server.CurrentTime, 3);
    }

    public void OnPlayerBlind(CCSPlayerController? victim, CCSPlayerController? attacker, float blindDuration)
    {
        if (!IsActive || _stage != RunnerStage.WaitDetonation || _currentJob == null || _currentResult == null) return;
        if (victim == null || !victim.IsValid) return;
        if (victim.Slot != _allyObserverSlot) return;
        if (attacker != null && attacker.IsValid && attacker.Slot != _testerSlot) return;

        _currentResult.AlliesBlindedCount++;
        if (blindDuration > _currentResult.MaxAllyBlindDuration)
        {
            _currentResult.MaxAllyBlindDuration = MathF.Round(blindDuration, 2);
        }

        if (_currentResult.DetonationConfirmed && _lastDetTargetRef != null)
        {
            EvaluateTacticalEffect(
                _currentJob.Entry.UtilityKind,
                _lastDetX, _lastDetY, _lastDetZ,
                _lastDetErr2D, _lastDetDz, _lastDetDistThrower2D,
                _lastDetTargetRef,
                _currentResult);
        }
    }

    public void OnDetonationObserved(string utilityKind, float x, float y, float z)
    {
        if (!IsActive || _stage != RunnerStage.WaitDetonation || _currentJob == null || _currentResult == null) return;
        if (!_currentResult.GrenadeThrownConfirmed) return;
        string normObserved = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        string normExpected = UtilityLifecycleTracker.NormalizeUtilityKind(_currentJob.Entry.UtilityKind);
        if (normObserved == "molotov")
        {
            _lastFireStartTime = Server.CurrentTime;
            _lastFireX = x;
            _lastFireY = y;
        }
        if (!string.Equals(normObserved, normExpected, StringComparison.OrdinalIgnoreCase)) return;

        float nowDet = Server.CurrentTime;
        _currentResult.DetonatedAtServerTime = MathF.Round(nowDet, 3);
        if (_currentResult.ThrownAtServerTime.HasValue)
        {
            _currentResult.ObservedFuseSeconds = MathF.Round(nowDet - _currentResult.ThrownAtServerTime.Value, 3);
        }

        var targetRef = ResolveTarget(_currentJob.Entry);
        float dx = x - targetRef.TargetX;
        float dy = y - targetRef.TargetY;
        float dz = z - targetRef.TargetZ;
        float err2D = MathF.Sqrt(dx * dx + dy * dy);
        float err3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);

        float tdx = x - _currentJob.Entry.ThrowOriginX;
        float tdy = y - _currentJob.Entry.ThrowOriginY;
        float distThrower2D = MathF.Sqrt(tdx * tdx + tdy * tdy);

        _detonationObservedAt = Server.CurrentTime;
        _lastDetTargetRef = targetRef;
        _lastDetX = x;
        _lastDetY = y;
        _lastDetZ = z;
        _lastDetErr2D = err2D;
        _lastDetDz = dz;
        _lastDetDistThrower2D = distThrower2D;

        _currentResult.DetonationConfirmed = true;
        _currentResult.LandingPosition = new[] { MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1) };
        _currentResult.Error2DUnits = MathF.Round(err2D, 1);
        _currentResult.Error3DUnits = MathF.Round(err3D, 1);
        _currentResult.LandingDeltaZ = MathF.Round(dz, 1);
        _currentResult.DistanceFromThrower2D = MathF.Round(distThrower2D, 1);

        EvaluateTacticalEffect(normExpected, x, y, z, err2D, dz, distThrower2D, targetRef, _currentResult);
    }

    private static void EvaluateTacticalEffect(
        string kind,
        float x, float y, float z,
        float err2D, float dz, float distThrower2D,
        LineupTargetReference target,
        LineupCalibrationAttemptResult res)
    {
        var eval = UtilityLineupTacticalEvaluator.EvaluateTacticalEffect(
            kind, x, y, z, err2D, dz, distThrower2D, target, res.AlliesBlindedCount, res.MaxAllyBlindDuration);
        res.TacticalEffectVerified = eval.Verified;
        res.TacticalEffectDetail = eval.Detail;
    }

    private void FinishAndExport()
    {
        _stage = RunnerStage.Finished;
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("CalibrationFinished");
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }

        string dir = @"E:\CS2_AI_Server\debug_logs";
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"lineup_calibration_report_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");

        var summaryByLineup = _results
            .GroupBy(r => r.LineupId)
            .Select(g =>
            {
                var list = g.ToList();
                int passed = list.Count(r => r.GrenadeThrownConfirmed && r.DetonationConfirmed && r.TacticalEffectVerified);
                var landed = list.Where(r => r.LandingPosition != null && r.LandingPosition.Length >= 2).ToList();
                float? spread2d = null;
                if (landed.Count >= 2)
                {
                    float sdx = landed[0].LandingPosition![0] - landed[1].LandingPosition![0];
                    float sdy = landed[0].LandingPosition![1] - landed[1].LandingPosition![1];
                    spread2d = MathF.Round(MathF.Sqrt(sdx * sdx + sdy * sdy), 1);
                }
                return new
                {
                    lineup_id = g.Key,
                    attempts = list.Count,
                    passed_attempts = passed,
                    eligible_for_real_validated = passed >= 2 && list.Count >= 2,
                    landing_spread_2d_units = spread2d,
                    mean_error_2d = list.Where(r => r.Error2DUnits.HasValue).Select(r => r.Error2DUnits!.Value).DefaultIfEmpty(-1f).Average(),
                    attempts_detail = list
                };
            })
            .ToList();

        var payload = new
        {
            schema = "csbot.lineup_calibration_report.v2",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            total_lineups = summaryByLineup.Count,
            validated_lineups_2of2 = summaryByLineup.Count(s => s.eligible_for_real_validated),
            thrown_confirmed_count = _results.Count(r => r.GrenadeThrownConfirmed),
            detonation_confirmed_count = _results.Count(r => r.DetonationConfirmed),
            lineups = summaryByLineup
        };

        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        File.WriteAllText(DoneFlagPath, path);
        Server.PrintToConsole($"[LineupCalibration] CONCLUIDO: {payload.validated_lineups_2of2}/{payload.total_lineups} validados (2/2), lancados={payload.thrown_confirmed_count}/{_results.Count} -> {path}");
    }

    private LineupTargetReference ResolveTarget(UtilityLineupEntry entry)
    {
        return UtilityLineupTacticalEvaluator.ResolveTarget(entry, _mapProfileManager);
    }

    private static CCSPlayerController? SelectTesterBot(string side)
    {
        var wantTeam = side.Equals("CT", StringComparison.OrdinalIgnoreCase)
            ? CsTeam.CounterTerrorist
            : CsTeam.Terrorist;
        var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
        return players.FirstOrDefault(p => p.Team == wantTeam) ?? players.FirstOrDefault();
    }

    private static void EnsureOnlyTargetGrenadeInInventory(CCSPlayerController bot, int expectedDef, string giveWeapon)
    {
        if (BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, expectedDef)) return;
        try
        {
            var weapons = bot.PlayerPawn.Value?.WeaponServices?.MyWeapons;
            if (weapons != null)
            {
                var toRemove = new List<CBasePlayerWeapon>();
                foreach (var handle in weapons)
                {
                    var w = handle.Value;
                    if (w == null || !w.IsValid) continue;
                    string dn = w.DesignerName ?? string.Empty;
                    if (BotLocomotionDriver.IsGrenadeWeapon(dn))
                    {
                        int def = (int)w.AttributeManager.Item.ItemDefinitionIndex;
                        if (!UtilityLineupCatalog.IsWeaponDefMatchUtility(def, expectedDef))
                        {
                            toRemove.Add(w);
                        }
                    }
                }
                foreach (var w in toRemove)
                {
                    try { w.Remove(); } catch { }
                }
            }
        }
        catch { }

        try { bot.GiveNamedItem(giveWeapon); } catch { }
    }

    private static int ResolveDefIndex(string kind, string side) => UtilityLifecycleTracker.NormalizeUtilityKind(kind) switch
    {
        "smoke" => 45,
        "flashbang" => 43,
        "molotov" => side.Equals("CT", StringComparison.OrdinalIgnoreCase) ? 48 : 46,
        "hegrenade" => 44,
        _ => 45
    };

    private static string ResolveGiveWeaponName(string kind, string side) => UtilityLifecycleTracker.NormalizeUtilityKind(kind) switch
    {
        "smoke" => "weapon_smokegrenade",
        "flashbang" => "weapon_flashbang",
        "molotov" => side.Equals("CT", StringComparison.OrdinalIgnoreCase) ? "weapon_incgrenade" : "weapon_molotov",
        "hegrenade" => "weapon_hegrenade",
        _ => "weapon_smokegrenade"
    };
}
