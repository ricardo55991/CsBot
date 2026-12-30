using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager;

public sealed class GameplaySpotEventRecord
{
    [JsonPropertyName("EventType")]
    public string EventType { get; set; } = string.Empty;

    [JsonPropertyName("TimestampUtc")]
    public string TimestampUtc { get; set; } = string.Empty;

    [JsonPropertyName("InternalRoundId")]
    public long InternalRoundId { get; set; }

    [JsonPropertyName("OfficialRoundNumber")]
    public int OfficialRoundNumber { get; set; }

    [JsonPropertyName("Team")]
    public string Team { get; set; } = string.Empty;

    [JsonPropertyName("BotSlot")]
    public int BotSlot { get; set; }

    [JsonPropertyName("Role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("TacticId")]
    public string TacticId { get; set; } = string.Empty;

    [JsonPropertyName("TacticRevision")]
    public int TacticRevision { get; set; }

    [JsonPropertyName("PlanStage")]
    public string PlanStage { get; set; } = string.Empty;

    [JsonPropertyName("SpotId")]
    public string SpotId { get; set; } = string.Empty;

    [JsonPropertyName("SpotUsage")]
    public string SpotUsage { get; set; } = string.Empty;

    [JsonPropertyName("AssociatedBombsite")]
    public string AssociatedBombsite { get; set; } = string.Empty;

    [JsonPropertyName("StartPosition")]
    public float[] StartPosition { get; set; } = Array.Empty<float>();

    [JsonPropertyName("TargetPosition")]
    public float[] TargetPosition { get; set; } = Array.Empty<float>();

    [JsonPropertyName("FinalPosition")]
    public float[] FinalPosition { get; set; } = Array.Empty<float>();

    [JsonPropertyName("StartTick")]
    public int StartTick { get; set; }

    [JsonPropertyName("EndTick")]
    public int EndTick { get; set; }

    [JsonPropertyName("ElapsedMs")]
    public float ElapsedMs { get; set; }

    [JsonPropertyName("DistanceRemaining")]
    public float DistanceRemaining { get; set; }

    [JsonPropertyName("RepathCount")]
    public int RepathCount { get; set; }

    [JsonPropertyName("RecoveryCount")]
    public int RecoveryCount { get; set; }

    [JsonPropertyName("AbandonReason")]
    public string AbandonReason { get; set; } = string.Empty;

    [JsonPropertyName("ReplacementSpotId")]
    public string ReplacementSpotId { get; set; } = string.Empty;

    [JsonPropertyName("requested_spot")]
    public string RequestedSpot { get; set; } = string.Empty;

    [JsonPropertyName("requested_side")]
    public string RequestedSide { get; set; } = string.Empty;

    [JsonPropertyName("requested_state")]
    public string RequestedState { get; set; } = string.Empty;

    [JsonPropertyName("requested_phase")]
    public string RequestedPhase { get; set; } = string.Empty;

    [JsonPropertyName("validation_result")]
    public string ValidationResult { get; set; } = "VALID";

    [JsonPropertyName("rejection_reason")]
    public string RejectionReason { get; set; } = "NONE";

    [JsonPropertyName("replacement_spot")]
    public string ReplacementSpot { get; set; } = string.Empty;

    [JsonPropertyName("replacement_reason")]
    public string ReplacementReason { get; set; } = string.Empty;

    [JsonPropertyName("fallback_used")]
    public bool FallbackUsed { get; set; }
}

public sealed class GameplaySpotTelemetryTracker : IDisposable
{
    public const string DefaultServerLogPath = @"E:\CS2_AI_Server\debug_logs\profile_v2_normal_match_events.jsonl";
    public const string PathOverrideEnvVar = "CSBOT_SPOT_TELEMETRY_PATH";
    public const long DefaultMaxFileSizeBytes = 32L * 1024L * 1024L;
    public const int DefaultChannelCapacity = 4096;
    private const int MaxBatchSize = 64;

    private sealed class ActiveSpotEpisode
    {
        public TacticalSpot Spot { get; set; } = new();
        public int BotSlot { get; set; }
        public string Team { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string TacticId { get; set; } = string.Empty;
        public int TacticRevision { get; set; }
        public string PlanStage { get; set; } = string.Empty;
        public string Usage { get; set; } = string.Empty;
        public string Bombsite { get; set; } = string.Empty;
        public Vector StartPos { get; set; } = new(0, 0, 0);
        public int StartTick { get; set; }
        public float StartTime { get; set; }
        public int RepathCount { get; set; }
        public int RecoveryCount { get; set; }
        public bool Reached { get; set; }
        public bool Holding { get; set; }
        public float HoldStartTime { get; set; }
        public UtilitySpotValidationOutcome? ValidationOutcome { get; set; }
    }

    private readonly CsBotManagerPlugin? _plugin;
    private readonly ConcurrentDictionary<int, ActiveSpotEpisode> _episodesBySlot = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly int NewLineByteCount = Utf8NoBom.GetByteCount(Environment.NewLine);

    private readonly string _logPath;
    private readonly string _backupLogPath;
    private readonly long _maxFileSizeBytes;
    private readonly Channel<string> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private readonly object _writerLifecycleLock = new();
    private StreamWriter? _writer;
    private long _currentFileBytes;
    private int _stopped;
    private long _enqueuedCount;
    private long _writtenCount;
    private long _droppedCount;

    internal string OutputPath => _logPath;
    internal string BackupPath => _backupLogPath;
    internal long MaxFileSizeBytes => _maxFileSizeBytes;
    internal long EnqueuedCount => Interlocked.Read(ref _enqueuedCount);
    internal long WrittenCount => Interlocked.Read(ref _writtenCount);
    internal long DroppedCount => Interlocked.Read(ref _droppedCount);

    public GameplaySpotTelemetryTracker(CsBotManagerPlugin? plugin)
        : this(plugin, null, DefaultMaxFileSizeBytes, DefaultChannelCapacity)
    {
    }

    public GameplaySpotTelemetryTracker(
        CsBotManagerPlugin? plugin,
        string? outputPath,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes,
        int channelCapacity = DefaultChannelCapacity)
    {
        _plugin = plugin;
        _logPath = ResolveOutputPath(outputPath);
        _backupLogPath = BuildBackupPath(_logPath);
        _maxFileSizeBytes = Math.Max(256L, maxFileSizeBytes);

        // Pre-rotation check on startup: rotate any pre-existing oversized file (e.g. ~749 MB) before opening active stream.
        TryRotateIfOversized();

        int boundedCapacity = Math.Max(1, channelCapacity);
        var options = new BoundedChannelOptions(boundedCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        };
        _channel = Channel.CreateBounded<string>(options, _ => Interlocked.Increment(ref _droppedCount));
        _writerTask = Task.Run(() => ConsumeLoopAsync(_cts.Token));
    }

    private static string ResolveOutputPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath.Trim();

        string? envPath = Environment.GetEnvironmentVariable(PathOverrideEnvVar);
        if (!string.IsNullOrWhiteSpace(envPath))
            return envPath.Trim();

        return DefaultServerLogPath;
    }

    private static string BuildBackupPath(string activePath)
    {
        string dir = Path.GetDirectoryName(activePath) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(activePath);
        string ext = Path.GetExtension(activePath);
        string fileName = string.IsNullOrEmpty(ext) ? $"{name}.prev.jsonl" : $"{name}.prev{ext}";
        return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
    }

    public UtilitySpotValidationContext BuildValidationContext(
        CCSPlayerController bot,
        Vector? currentPos,
        ISet<string>? occupiedSpots = null,
        ISet<string>? blacklistedSpots = null)
    {
        bool isT = bot.Team == CsTeam.Terrorist;
        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        bool isBombPlanted = _plugin?.IsBombPlantedState ?? false;
        bool isFreezeTime = _plugin?.IsFreezeTimeState ?? false;
        bool hasC4 = bot.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName?.Contains("c4", StringComparison.OrdinalIgnoreCase) == true;
        string phase = isBombPlanted
            ? (isT ? "PostPlant" : "Retake")
            : (isFreezeTime ? "Setup" : (_plugin?.CurrentPlan?.RoundTempo.ToString() ?? "MapControl"));
        string state = isBombPlanted
            ? (isCt ? "RETAKE" : "HOLD")
            : (isT && hasC4 ? "OBJECTIVE" : "HOLD");
        string role = _plugin?.RoleManager?.GetBotRole(bot)?.ToString() ?? "Rotator";

        return new UtilitySpotValidationContext
        {
            MapName = "de_mirage",
            RequestedSide = isT ? "TR" : "CT",
            RequestedState = state,
            RequestedPhase = phase,
            Role = role,
            ObjectiveEligible = isT && (isBombPlanted || hasC4),
            RetakeEligible = isCt && isBombPlanted,
            IsBombPlanted = isBombPlanted,
            CurrentX = currentPos?.X ?? 0f,
            CurrentY = currentPos?.Y ?? 0f,
            CurrentZ = currentPos?.Z ?? 0f,
            OccupiedSpotIds = occupiedSpots ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            BlacklistedSpotIds = blacklistedSpots ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };
    }

    public void OnSpotAssigned(int slot, CCSPlayerController bot, TacticalSpot spot, Vector startPos, int gameTick, float currentTime, UtilitySpotValidationOutcome? validationOutcome = null)
    {
        var episode = CreateEpisode(slot, bot, spot, startPos, gameTick, currentTime, validationOutcome);
        _episodesBySlot[slot] = episode;

        EmitEvent("SPOT_ASSIGNED", episode, startPos, gameTick, currentTime);
        EmitEvent("SPOT_NAVIGATION_STARTED", episode, startPos, gameTick, currentTime);
    }

    public void OnSpotReached(int slot, CCSPlayerController bot, Vector curPos, int gameTick, float currentTime)
    {
        if (!_episodesBySlot.TryGetValue(slot, out var ep)) return;
        if (ep.Reached) return;

        ep.Reached = true;
        ep.Holding = true;
        ep.HoldStartTime = currentTime;

        EmitEvent("SPOT_REACHED", ep, curPos, gameTick, currentTime);
        EmitEvent("SPOT_HOLD_STARTED", ep, curPos, gameTick, currentTime);
    }

    public void OnSpotHoldEnded(int slot, CCSPlayerController bot, Vector curPos, int gameTick, float currentTime, string reason)
    {
        if (!_episodesBySlot.TryGetValue(slot, out var ep)) return;
        if (!ep.Holding) return;

        ep.Holding = false;
        EmitEvent("SPOT_HOLD_ENDED", ep, curPos, gameTick, currentTime, abandonReason: reason);
    }

    public void OnSpotRepath(int slot, CCSPlayerController bot, Vector curPos, int gameTick, float currentTime)
    {
        if (!_episodesBySlot.TryGetValue(slot, out var ep)) return;
        ep.RepathCount++;
        EmitEvent("SPOT_REPATH", ep, curPos, gameTick, currentTime);
    }

    public void OnSpotRecovery(int slot, CCSPlayerController bot, Vector curPos, int gameTick, float currentTime)
    {
        if (!_episodesBySlot.TryGetValue(slot, out var ep)) return;
        ep.RecoveryCount++;
        EmitEvent("SPOT_RECOVERY", ep, curPos, gameTick, currentTime);
    }

    public void OnSpotReplaced(int slot, CCSPlayerController bot, TacticalSpot newSpot, Vector curPos, int gameTick, float currentTime, string reason, UtilitySpotValidationOutcome? validationOutcome = null)
    {
        if (!_episodesBySlot.TryGetValue(slot, out var oldEp)) return;

        EmitEvent("SPOT_REPLACED", oldEp, curPos, gameTick, currentTime, abandonReason: reason, replacementSpotId: newSpot.Id);

        var newEp = CreateEpisode(slot, bot, newSpot, curPos, gameTick, currentTime, validationOutcome);
        _episodesBySlot[slot] = newEp;

        EmitEvent("SPOT_ASSIGNED", newEp, curPos, gameTick, currentTime);
        EmitEvent("SPOT_NAVIGATION_STARTED", newEp, curPos, gameTick, currentTime);
    }

    public void OnSpotAbandoned(int slot, CCSPlayerController bot, Vector curPos, int gameTick, float currentTime, string reason)
    {
        if (!_episodesBySlot.TryRemove(slot, out var ep)) return;

        if (ep.Holding)
        {
            EmitEvent("SPOT_HOLD_ENDED", ep, curPos, gameTick, currentTime, abandonReason: reason);
        }
        EmitEvent("SPOT_ABANDONED", ep, curPos, gameTick, currentTime, abandonReason: reason);
    }

    public void OnRoundEnd()
    {
        _episodesBySlot.Clear();
    }

    private ActiveSpotEpisode CreateEpisode(int slot, CCSPlayerController bot, TacticalSpot spot, Vector startPos, int gameTick, float currentTime, UtilitySpotValidationOutcome? validationOutcome = null)
    {
        string teamStr = bot.Team == CsTeam.CounterTerrorist ? "CT" : "TR";
        string roleStr = _plugin?.RoleManager?.GetBotRole(bot)?.ToString() ?? "Rifle";
        var plan = _plugin?.CurrentPlan;
        string tacticId = plan?.TacticName ?? (teamStr == "CT" ? "CT_STANDARD_2_1_2_BALANCED" : "TR_DEFAULT_DEFAULT");
        int tacticRev = plan?.TacticRevision ?? 1;
        string planStage = plan?.RoundTempo.ToString() ?? "Staging";
        string usageStr = spot.Usage.ToString();
        string bombsite = PresetSpatialValidator.DetermineSpotBombsite(spot);

        return new ActiveSpotEpisode
        {
            Spot = spot,
            BotSlot = slot,
            Team = teamStr,
            Role = roleStr,
            TacticId = tacticId,
            TacticRevision = tacticRev,
            PlanStage = planStage,
            Usage = usageStr,
            Bombsite = bombsite,
            StartPos = new Vector(startPos.X, startPos.Y, startPos.Z),
            StartTick = gameTick,
            StartTime = currentTime,
            RepathCount = 0,
            RecoveryCount = 0,
            Reached = false,
            Holding = false,
            HoldStartTime = 0f,
            ValidationOutcome = validationOutcome
        };
    }

    private void EmitEvent(
        string eventType,
        ActiveSpotEpisode ep,
        Vector curPos,
        int gameTick,
        float currentTime,
        string abandonReason = "",
        string replacementSpotId = "")
    {
        long internalRoundId = _plugin?.LifecycleManager?.CurrentInternalRoundId ?? 1L;
        int officialRound = _plugin?.LifecycleManager?.CurrentRound?.OfficialRoundNumber ?? 1;

        float dx = curPos.X - ep.Spot.X;
        float dy = curPos.Y - ep.Spot.Y;
        float dz = curPos.Z - ep.Spot.Z;
        float distRem = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        float elapsedMs = Math.Max(0f, (currentTime - ep.StartTime) * 1000f);

        var record = new GameplaySpotEventRecord
        {
            EventType = eventType,
            TimestampUtc = DateTime.UtcNow.ToString("O"),
            InternalRoundId = internalRoundId,
            OfficialRoundNumber = officialRound,
            Team = ep.Team,
            BotSlot = ep.BotSlot,
            Role = ep.Role,
            TacticId = ep.TacticId,
            TacticRevision = ep.TacticRevision,
            PlanStage = ep.PlanStage,
            SpotId = ep.Spot.Id,
            SpotUsage = ep.Usage,
            AssociatedBombsite = ep.Bombsite,
            StartPosition = new[]
            {
                MathF.Round(ep.StartPos.X, 1),
                MathF.Round(ep.StartPos.Y, 1),
                MathF.Round(ep.StartPos.Z, 1)
            },
            TargetPosition = new[]
            {
                MathF.Round(ep.Spot.X, 1),
                MathF.Round(ep.Spot.Y, 1),
                MathF.Round(ep.Spot.Z, 1)
            },
            FinalPosition = new[]
            {
                MathF.Round(curPos.X, 1),
                MathF.Round(curPos.Y, 1),
                MathF.Round(curPos.Z, 1)
            },
            StartTick = ep.StartTick,
            EndTick = gameTick,
            ElapsedMs = MathF.Round(elapsedMs, 1),
            DistanceRemaining = MathF.Round(distRem, 1),
            RepathCount = ep.RepathCount,
            RecoveryCount = ep.RecoveryCount,
            AbandonReason = abandonReason,
            ReplacementSpotId = replacementSpotId,
            RequestedSpot = ep.ValidationOutcome?.RequestedSpot ?? ep.Spot.Id,
            RequestedSide = ep.ValidationOutcome?.RequestedSide ?? ep.Team,
            RequestedState = ep.ValidationOutcome?.RequestedState ?? ep.Usage,
            RequestedPhase = ep.ValidationOutcome?.RequestedPhase ?? ep.PlanStage,
            ValidationResult = ep.ValidationOutcome?.ValidationResult ?? "VALID",
            RejectionReason = (ep.ValidationOutcome?.RejectionReason ?? SpotAssignmentRejectionReason.NONE).ToString(),
            ReplacementSpot = ep.ValidationOutcome?.ReplacementSpot ?? replacementSpotId,
            ReplacementReason = ep.ValidationOutcome?.ReplacementReason ?? string.Empty,
            FallbackUsed = ep.ValidationOutcome?.FallbackUsed ?? false
        };

        string jsonLine = JsonSerializer.Serialize(record);
        WriteLineSafe(jsonLine);
    }

    private void WriteLineSafe(string line)
    {
        EnqueueSerializedLine(line);
    }

    internal bool EnqueueSerializedLine(string line)
    {
        if (string.IsNullOrEmpty(line) || Volatile.Read(ref _stopped) != 0)
            return false;

        if (_channel.Writer.TryWrite(line))
        {
            Interlocked.Increment(ref _enqueuedCount);
            return true;
        }
        return false;
    }

    public async Task FlushAndStopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            _channel.Writer.TryComplete();
        }

        try
        {
            var completed = await Task.WhenAny(_writerTask, Task.Delay(5000)).ConfigureAwait(false);
            if (completed != _writerTask)
            {
                _cts.Cancel();
                await Task.WhenAny(_writerTask, Task.Delay(1000)).ConfigureAwait(false);
            }
            else
            {
                await _writerTask.ConfigureAwait(false);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            FlushAndStopAsync().GetAwaiter().GetResult();
        }
        catch { }
        try
        {
            _cts.Dispose();
        }
        catch { }
    }

    private async Task ConsumeLoopAsync(CancellationToken ct)
    {
        try
        {
            // Ensure pre-existing oversized file is rotated before opening active stream.
            TryRotateIfOversized();

            while (await _channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                int batch = 0;
                while (batch < MaxBatchSize && _channel.Reader.TryRead(out var line))
                {
                    WriteBufferedLine(line);
                    batch++;
                }
                FlushWriterSafe();
            }
        }
        catch (OperationCanceledException)
        {
            // Drain any remaining buffered lines on cancellation unless disk failed.
        }
        catch { }
        finally
        {
            try
            {
                while (_channel.Reader.TryRead(out var remaining))
                {
                    WriteBufferedLine(remaining);
                }
            }
            catch { }
            CloseWriterSafe();
        }
    }

    private void TryRotateIfOversized()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_logPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (File.Exists(_logPath))
            {
                var info = new FileInfo(_logPath);
                if (info.Length >= _maxFileSizeBytes)
                {
                    RotateToBackupFile();
                }
            }
        }
        catch { }
    }

    private void EnsureWriterOpen()
    {
        if (_writer != null) return;

        string? dir = Path.GetDirectoryName(_logPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(_logPath))
        {
            var info = new FileInfo(_logPath);
            if (info.Length >= _maxFileSizeBytes)
            {
                RotateToBackupFile();
                _currentFileBytes = 0;
            }
            else
            {
                _currentFileBytes = info.Length;
            }
        }
        else
        {
            _currentFileBytes = 0;
        }

        var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 16384);
        _writer = new StreamWriter(fs, Utf8NoBom) { AutoFlush = false };
    }

    private void WriteBufferedLine(string line)
    {
        try
        {
            lock (_writerLifecycleLock)
            {
                EnsureWriterOpen();
                int lineBytes = Utf8NoBom.GetByteCount(line) + NewLineByteCount;
                if (_currentFileBytes > 0 && (_currentFileBytes + lineBytes) > _maxFileSizeBytes)
                {
                    CloseWriterNoLock();
                    RotateToBackupFile();
                    EnsureWriterOpen();
                }

                _writer?.WriteLine(line);
                _currentFileBytes += lineBytes;
                Interlocked.Increment(ref _writtenCount);
            }
        }
        catch { }
    }

    private void FlushWriterSafe()
    {
        try
        {
            lock (_writerLifecycleLock)
            {
                _writer?.Flush();
            }
        }
        catch { }
    }

    private void CloseWriterSafe()
    {
        lock (_writerLifecycleLock)
        {
            CloseWriterNoLock();
        }
    }

    private void CloseWriterNoLock()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch { }
        finally
        {
            _writer = null;
        }
    }

    private void RotateToBackupFile()
    {
        try
        {
            if (!File.Exists(_logPath)) return;
            File.Move(_logPath, _backupLogPath, overwrite: true);
            _currentFileBytes = 0;
        }
        catch
        {
            try
            {
                if (File.Exists(_backupLogPath)) File.Delete(_backupLogPath);
                if (File.Exists(_logPath)) File.Move(_logPath, _backupLogPath);
                _currentFileBytes = 0;
            }
            catch { }
        }
    }
}
