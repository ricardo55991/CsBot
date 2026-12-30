using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Telemetry;

public enum FreezeTimeMovementClassification
{
    INSUFFICIENT_EVIDENCE = 0,
    NORMAL_FREEZE_RELEASE = 1,
    POSITION_TELEPORT = 2,
    VELOCITY_ONLY_TELEPORT = 3,
    ANGLE_ONLY_TELEPORT = 4,
    EARLY_MOVEMENT = 5,
    VISUAL_ARTIFACT = 6
}

public sealed class FreezeTimeSlotEpisode
{
    public int RoundId { get; init; }
    public int Slot { get; init; }
    public string Team { get; set; } = string.Empty;
    public bool HasC4 { get; set; }
    public bool HasSpawnSample { get; set; }
    public int SpawnTick { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
    public float SpawnZ { get; set; }
    public float LastX { get; set; }
    public float LastY { get; set; }
    public float LastZ { get; set; }
    public bool HasLastPos { get; set; }
    public int RoundFreezeEndTick { get; set; }
    public int FirstNavOrderTick { get; set; } = -1;
    public string FirstNavOrderIntent { get; set; } = string.Empty;
    public int FirstPhysicalMovementTick { get; set; } = -1;
    public float MaxFreezeDisplacementUnits { get; set; }
    public float MaxFreezeSpeed2D { get; set; }
    public bool HasPositionTeleportDuringFreeze { get; set; }
    public bool HasVelocityOnlyTeleportDuringFreeze { get; set; }
    public bool HasAngleOnlyTeleportDuringFreeze { get; set; }
    public bool HasEarlyPhysicalMovement { get; set; }
    public bool HasSubUnitJitterOrRespawnOnly { get; set; }
    public int TeleportCallCountDuringFreeze { get; set; }
    public List<string> TeleportCallersDuringFreeze { get; } = new();
    public FreezeTimeMovementClassification Classification { get; set; } = FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;
}

/// <summary>
/// TR-04: Instrumentação estritamente observacional (ZERO correção preventiva, ZERO alteração de freeze time/spawn)
/// para diagnosticar possível movimento ou teleporte do portador da C4 durante o freeze time.
/// Padrão assíncrono não-bloqueante UTF-8 sem BOM; custo nulo fora da janela [RoundStart .. FreezeEnd + 32 ticks].
/// </summary>
public sealed class FreezeTimeC4AuditLogger : IDisposable
{
    public const int DefaultQueueCapacity = 4096;
    public const int PostFreezeObservationWindowTicks = 32;
    public const int SpawnStabilizationTicks = 8;
    public const float EarlyMovementDispThresholdUnits = 4.0f;
    public const float EarlyMovementSpeedThresholdUnits = 10.0f;
    private const string SchemaVersion = "csbot.freeze_time_c4_audit.v1";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static FreezeTimeC4AuditLogger? _activeInstance;

    private readonly BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> _queue;
    private readonly ConcurrentDictionary<int, FreezeTimeSlotEpisode> _episodesBySlot = new();
    private readonly List<object> _roundSummaries = new();
    private readonly object _stateLock = new();
    private readonly object _exportLock = new();
    private bool _currentRoundSummarized;
    private readonly string _outputDir;
    private readonly string _filePath;
    private readonly string _summaryPath;
    private readonly string _matchId;
    private readonly Thread _writerThread;
    private readonly CancellationTokenSource _stopCts = new();
    private int _disposed;
    private volatile bool _isFreezeTimeActive;
    private int _currentRoundId;
    private int _roundStartTick;
    private int _roundFreezeEndTick = -1;
    private float _roundFreezeEndTime = -1f;
    private int _lastObservedTick = -1;
    private long _enqueuedCount;
    private long _writtenCount;
    private long _droppedCount;
    private long _writeErrorCount;
    private long _teleportEventsObserved;

    public string MatchId => _matchId;
    public string FilePath => _filePath;
    public string SummaryPath => _summaryPath;
    public bool IsObservationWindowActive
    {
        get
        {
            if (_isFreezeTimeActive) return true;
            int fe = Volatile.Read(ref _roundFreezeEndTick);
            int lt = Volatile.Read(ref _lastObservedTick);
            return fe > 0 && lt >= 0 && (lt - fe) <= PostFreezeObservationWindowTicks;
        }
    }
    public long EnqueuedCount => Interlocked.Read(ref _enqueuedCount);
    public long WrittenCount => Interlocked.Read(ref _writtenCount);
    public long DroppedCount => Interlocked.Read(ref _droppedCount);
    public long WriteErrorCount => Interlocked.Read(ref _writeErrorCount);
    public long TeleportEventsObserved => Interlocked.Read(ref _teleportEventsObserved);

    public FreezeTimeC4AuditLogger(string outputDir, string matchId, bool registerAsGlobalActive = true, int queueCapacity = DefaultQueueCapacity)
    {
        _outputDir = outputDir;
        _matchId = string.IsNullOrWhiteSpace(matchId) ? $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}" : matchId;
        Directory.CreateDirectory(outputDir);
        string safeMatchId = SanitizeFileSegment(_matchId);
        _filePath = Path.Combine(outputDir, $"freeze_time_c4_audit_{safeMatchId}.jsonl");
        _summaryPath = Path.Combine(outputDir, $"freeze_time_c4_summary_{safeMatchId}.json");
        _queue = new BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)>(Math.Max(64, queueCapacity));
        _writerThread = new Thread(DrainLoop)
        {
            IsBackground = true,
            Name = "CsBot_FreezeTimeC4Writer"
        };
        _writerThread.Start();
        if (registerAsGlobalActive)
        {
            Volatile.Write(ref _activeInstance, this);
        }
    }

    public static void SetActiveInstance(FreezeTimeC4AuditLogger? instance) => Volatile.Write(ref _activeInstance, instance);

    /// <summary>
    /// Classificação pura e determinística por episódio de slot no freeze time.
    /// Nunca classifica qualquer pawn.Teleport como teleporte posicional.
    /// </summary>
    public static FreezeTimeMovementClassification ClassifyEpisode(FreezeTimeSlotEpisode ep)
    {
        if (ep == null) return FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;
        if (!ep.HasSpawnSample) return FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;
        if (ep.RoundFreezeEndTick <= 0 && !ep.HasPositionTeleportDuringFreeze && !ep.HasEarlyPhysicalMovement)
            return FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;

        if (ep.HasPositionTeleportDuringFreeze)
            return FreezeTimeMovementClassification.POSITION_TELEPORT;

        if (ep.HasEarlyPhysicalMovement)
            return FreezeTimeMovementClassification.EARLY_MOVEMENT;

        if (ep.HasVelocityOnlyTeleportDuringFreeze)
            return FreezeTimeMovementClassification.VELOCITY_ONLY_TELEPORT;

        if (ep.HasAngleOnlyTeleportDuringFreeze)
            return FreezeTimeMovementClassification.ANGLE_ONLY_TELEPORT;

        if (ep.HasSubUnitJitterOrRespawnOnly && ep.MaxFreezeDisplacementUnits <= 2.0f)
            return FreezeTimeMovementClassification.VISUAL_ARTIFACT;

        if (ep.FirstPhysicalMovementTick < 0 || (ep.RoundFreezeEndTick > 0 && ep.FirstPhysicalMovementTick >= ep.RoundFreezeEndTick))
            return FreezeTimeMovementClassification.NORMAL_FREEZE_RELEASE;

        return FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;
    }

    public void OnRoundStart(int roundId, int tick, float serverTime)
    {
        FinalizeAndRecordRoundSummary(tick, serverTime, reason: "ROUND_START_ROLLOVER");
        lock (_stateLock)
        {
            _episodesBySlot.Clear();
            _currentRoundSummarized = false;
        }
        Volatile.Write(ref _currentRoundId, roundId);
        Volatile.Write(ref _roundStartTick, tick);
        Volatile.Write(ref _roundFreezeEndTick, -1);
        _roundFreezeEndTime = -1f;
        Volatile.Write(ref _lastObservedTick, tick);
        _isFreezeTimeActive = true;

        EmitEvent("ROUND_START", tick, serverTime, -1, "", false, null, null, null, null, null, null,
            "", "", "", "", false, null, null, null, false, false, null, null, null,
            "FreezeTime", 0f, 0f, FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE);
    }

    public void OnRoundFreezeEnd(int roundId, int tick, float serverTime)
    {
        Volatile.Write(ref _currentRoundId, roundId);
        Volatile.Write(ref _roundFreezeEndTick, tick);
        _roundFreezeEndTime = serverTime;
        Volatile.Write(ref _lastObservedTick, tick);
        _isFreezeTimeActive = false;

        foreach (var ep in _episodesBySlot.Values)
        {
            ep.RoundFreezeEndTick = tick;
            ep.Classification = ClassifyEpisode(ep);
        }

        EmitEvent("ROUND_FREEZE_END", tick, serverTime, -1, "", false, null, null, null, null, null, null,
            "", "", "", "", false, null, null, null, false, false, null, null, null,
            "FreezeReleased", 0f, 0f, FreezeTimeMovementClassification.NORMAL_FREEZE_RELEASE);
    }

    public void OnPlayerSpawn(int slot, string team, bool hasC4, float px, float py, float pz, float vx, float vy, float vz, int tick, float serverTime, bool isFreezeTime)
    {
        if (slot < 0) return;
        Volatile.Write(ref _lastObservedTick, tick);
        int roundId = Volatile.Read(ref _currentRoundId);
        var ep = _episodesBySlot.GetOrAdd(slot, s => new FreezeTimeSlotEpisode { RoundId = roundId, Slot = s });
        bool isRespawnDuringFreeze = ep.HasSpawnSample && isFreezeTime && (tick - ep.SpawnTick) > SpawnStabilizationTicks;
        ep.Team = team ?? ep.Team;
        ep.HasC4 = hasC4;
        if (!ep.HasSpawnSample || isRespawnDuringFreeze)
        {
            if (isRespawnDuringFreeze)
            {
                float rdx = px - ep.SpawnX;
                float rdy = py - ep.SpawnY;
                float rDisp = MathF.Sqrt(rdx * rdx + rdy * rdy);
                if (rDisp <= 2.0f) ep.HasSubUnitJitterOrRespawnOnly = true;
            }
            ep.HasSpawnSample = true;
            ep.SpawnTick = tick;
            ep.SpawnX = px;
            ep.SpawnY = py;
            ep.SpawnZ = pz;
        }
        ep.LastX = px;
        ep.LastY = py;
        ep.LastZ = pz;
        ep.HasLastPos = true;

        EmitEvent(isRespawnDuringFreeze ? "RESPAWN_DURING_FREEZE" : "PLAYER_SPAWN",
            tick, serverTime, slot, team ?? "", hasC4,
            px, py, pz, vx, vy, vz,
            "", "", "", "",
            false, null, null, null, false, false, null, null, null,
            isFreezeTime ? "FreezeSpawn" : "LiveSpawn", 0f, 0f,
            FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE);
    }

    public void ObservePlayerTick(
        int slot,
        string team,
        bool hasC4,
        float px, float py, float pz,
        float vx, float vy, float vz,
        string movementIntent,
        string winningWriter,
        string leaseOwner,
        string objectiveState,
        int tick,
        float serverTime,
        bool isFreezeTime)
    {
        if (slot < 0) return;
        Volatile.Write(ref _lastObservedTick, tick);
        int fe = Volatile.Read(ref _roundFreezeEndTick);
        if (!isFreezeTime && fe > 0 && (tick - fe) > PostFreezeObservationWindowTicks)
            return;

        int roundId = Volatile.Read(ref _currentRoundId);
        var ep = _episodesBySlot.GetOrAdd(slot, s => new FreezeTimeSlotEpisode { RoundId = roundId, Slot = s });
        ep.Team = team ?? ep.Team;
        ep.HasC4 = ep.HasC4 || hasC4;
        if (fe > 0) ep.RoundFreezeEndTick = fe;

        if (!ep.HasSpawnSample)
        {
            ep.HasSpawnSample = true;
            ep.SpawnTick = tick;
            ep.SpawnX = px;
            ep.SpawnY = py;
            ep.SpawnZ = pz;
        }

        float dispX = px - ep.SpawnX;
        float dispY = py - ep.SpawnY;
        float dispFromSpawn2D = MathF.Sqrt(dispX * dispX + dispY * dispY);
        float deltaPos2D = 0f;
        if (ep.HasLastPos)
        {
            float dpx = px - ep.LastX;
            float dpy = py - ep.LastY;
            deltaPos2D = MathF.Sqrt(dpx * dpx + dpy * dpy);
        }
        ep.LastX = px;
        ep.LastY = py;
        ep.LastZ = pz;
        ep.HasLastPos = true;

        float speed2D = MathF.Sqrt(vx * vx + vy * vy);
        bool hasNavIntent = !string.IsNullOrEmpty(movementIntent) &&
                            !string.Equals(movementIntent, "NONE", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(movementIntent, "HoldStop", StringComparison.OrdinalIgnoreCase);

        if (hasNavIntent && ep.FirstNavOrderTick < 0)
        {
            ep.FirstNavOrderTick = tick;
            ep.FirstNavOrderIntent = movementIntent;
            EmitEvent("FIRST_NAV_ORDER", tick, serverTime, slot, ep.Team, hasC4,
                px, py, pz, vx, vy, vz,
                movementIntent, winningWriter, leaseOwner, "",
                false, null, null, null, false, false, null, null, null,
                objectiveState, dispFromSpawn2D, deltaPos2D, ClassifyEpisode(ep));
        }

        bool isMovingPhysically = dispFromSpawn2D > EarlyMovementDispThresholdUnits || speed2D > EarlyMovementSpeedThresholdUnits;
        if (isFreezeTime)
        {
            if (dispFromSpawn2D > ep.MaxFreezeDisplacementUnits) ep.MaxFreezeDisplacementUnits = dispFromSpawn2D;
            if (speed2D > ep.MaxFreezeSpeed2D) ep.MaxFreezeSpeed2D = speed2D;
            if (deltaPos2D > 0.05f && deltaPos2D <= 2.0f && dispFromSpawn2D <= 2.0f)
                ep.HasSubUnitJitterOrRespawnOnly = true;

            if (isMovingPhysically && (tick - ep.SpawnTick) > SpawnStabilizationTicks)
            {
                bool firstEarly = !ep.HasEarlyPhysicalMovement;
                ep.HasEarlyPhysicalMovement = true;
                if (ep.FirstPhysicalMovementTick < 0) ep.FirstPhysicalMovementTick = tick;
                if (firstEarly || hasC4)
                {
                    EmitEvent(firstEarly ? "FIRST_PHYSICAL_MOVEMENT" : "FREEZE_MOVEMENT_SAMPLE",
                        tick, serverTime, slot, ep.Team, hasC4,
                        px, py, pz, vx, vy, vz,
                        movementIntent, winningWriter, leaseOwner, "",
                        false, null, null, null, false, false, null, null, null,
                        objectiveState, dispFromSpawn2D, deltaPos2D, ClassifyEpisode(ep));
                }
            }
        }
        else if (isMovingPhysically && ep.FirstPhysicalMovementTick < 0)
        {
            ep.FirstPhysicalMovementTick = tick;
            EmitEvent("FIRST_PHYSICAL_MOVEMENT", tick, serverTime, slot, ep.Team, hasC4,
                px, py, pz, vx, vy, vz,
                movementIntent, winningWriter, leaseOwner, "",
                false, null, null, null, false, false, null, null, null,
                objectiveState, dispFromSpawn2D, deltaPos2D, ClassifyEpisode(ep));
        }
    }

    public void RecordC4DisciplineObservation(int slot, string team, bool hasC4, string phase, string detail, int tick, float serverTime, bool isFreezeTime)
    {
        EmitEvent("C4_DISCIPLINE_OBSERVED", tick, serverTime, slot, team ?? "", hasC4,
            null, null, null, null, null, null,
            phase ?? "", "EconomyManager.EnforceC4Discipline", "", "",
            false, null, null, null, false, false, null, null, null,
            detail ?? "", 0f, 0f, FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE);
    }

    /// <summary>
    /// Hook estático ultraleve chamado junto aos pontos de produção pawn.Teleport(...).
    /// No-op instantâneo se não houver instância ativa ou fora da janela [RoundStart .. FreezeEnd + 32 ticks].
    /// </summary>
    public static void NotifyPawnTeleport(int slot, Vector? pos, QAngle? ang, Vector? vel, string callerOrigin, int tick = -1, float serverTime = -1f)
    {
        var inst = Volatile.Read(ref _activeInstance);
        if (inst == null || !inst.IsObservationWindowActive) return;
        inst.RecordPawnTeleportRaw(
            slot,
            pos != null, pos?.X, pos?.Y, pos?.Z,
            ang != null,
            vel != null, vel?.X, vel?.Y, vel?.Z,
            callerOrigin,
            tick >= 0 ? tick : Volatile.Read(ref inst._lastObservedTick),
            serverTime);
    }

    public void RecordPawnTeleportRaw(
        int slot,
        bool hasPos, float? tx, float? ty, float? tz,
        bool hasAng,
        bool hasVel, float? vx, float? vy, float? vz,
        string callerOrigin,
        int tick,
        float serverTime)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        bool inFreeze = _isFreezeTimeActive;
        int fe = Volatile.Read(ref _roundFreezeEndTick);
        if (!inFreeze && fe > 0 && (tick - fe) > PostFreezeObservationWindowTicks)
            return;

        Interlocked.Increment(ref _teleportEventsObserved);
        int roundId = Volatile.Read(ref _currentRoundId);
        var ep = _episodesBySlot.GetOrAdd(slot, s => new FreezeTimeSlotEpisode { RoundId = roundId, Slot = s });

        FreezeTimeMovementClassification cls = FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE;
        if (inFreeze)
        {
            lock (_stateLock)
            {
                ep.TeleportCallCountDuringFreeze++;
                if (!string.IsNullOrEmpty(callerOrigin) && ep.TeleportCallersDuringFreeze.Count < 8 && !ep.TeleportCallersDuringFreeze.Contains(callerOrigin))
                {
                    ep.TeleportCallersDuringFreeze.Add(callerOrigin);
                }
                if (hasPos)
                {
                    ep.HasPositionTeleportDuringFreeze = true;
                    cls = FreezeTimeMovementClassification.POSITION_TELEPORT;
                }
                else if (hasVel)
                {
                    ep.HasVelocityOnlyTeleportDuringFreeze = true;
                    cls = FreezeTimeMovementClassification.VELOCITY_ONLY_TELEPORT;
                }
                else if (hasAng)
                {
                    ep.HasAngleOnlyTeleportDuringFreeze = true;
                    cls = FreezeTimeMovementClassification.ANGLE_ONLY_TELEPORT;
                }
            }
        }

        EmitEvent("PAWN_TELEPORT_CALL", tick, serverTime, slot, ep.Team, ep.HasC4,
            ep.HasLastPos ? ep.LastX : null, ep.HasLastPos ? ep.LastY : null, ep.HasLastPos ? ep.LastZ : null,
            null, null, null,
            "", "", "", callerOrigin ?? "UNKNOWN",
            hasPos, tx, ty, tz,
            hasAng,
            hasVel, vx, vy, vz,
            inFreeze ? "FreezeTime" : "PostFreezeWindow",
            0f, 0f, cls);
    }

    public void FinalizeAndRecordRoundSummary(int tick, float serverTime, string reason = "ROUND_END")
    {
        int roundId = Volatile.Read(ref _currentRoundId);
        int fe = Volatile.Read(ref _roundFreezeEndTick);
        FreezeTimeSlotEpisode? c4Ep;
        List<object> slotSummaries;
        lock (_stateLock)
        {
            if (_currentRoundSummarized || _episodesBySlot.IsEmpty) return;
            _currentRoundSummarized = true;
            slotSummaries = new List<object>();
            var ordered = _episodesBySlot.Values.OrderBy(e => e.Slot).ToList();
            foreach (var ep in ordered)
            {
                if (fe > 0 && ep.RoundFreezeEndTick <= 0) ep.RoundFreezeEndTick = fe;
                ep.Classification = ClassifyEpisode(ep);
                slotSummaries.Add(new
                {
                    slot = ep.Slot,
                    team = ep.Team,
                    has_c4 = ep.HasC4,
                    spawn_tick = ep.SpawnTick,
                    round_freezetime_end_tick = ep.RoundFreezeEndTick,
                    first_nav_order_tick = ep.FirstNavOrderTick,
                    first_nav_order_intent = ep.FirstNavOrderIntent,
                    first_physical_movement_tick = ep.FirstPhysicalMovementTick,
                    max_freeze_disp_2d = SafeFinite(ep.MaxFreezeDisplacementUnits, 2),
                    max_freeze_speed_2d = SafeFinite(ep.MaxFreezeSpeed2D, 2),
                    teleport_calls_during_freeze = ep.TeleportCallCountDuringFreeze,
                    teleport_callers = ep.TeleportCallersDuringFreeze.ToArray(),
                    classification = ep.Classification.ToString()
                });
            }
            c4Ep = ordered.FirstOrDefault(e => e.HasC4);
            var summaryObj = new
            {
                round_id = roundId,
                reason,
                round_freezetime_end_tick = fe,
                c4_carrier_slot = c4Ep?.Slot,
                c4_carrier_classification = c4Ep?.Classification.ToString() ?? FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE.ToString(),
                slots = slotSummaries
            };
            _roundSummaries.Add(summaryObj);
        }

        EmitEvent("ROUND_FREEZE_SUMMARY", tick, serverTime,
            c4Ep?.Slot ?? -1, c4Ep?.Team ?? "", c4Ep != null,
            null, null, null, null, null, null,
            c4Ep?.FirstNavOrderIntent ?? "", "", "", "",
            false, null, null, null, false, false, null, null, null,
            reason, c4Ep?.MaxFreezeDisplacementUnits ?? 0f, 0f,
            c4Ep?.Classification ?? FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE);
    }

    public FreezeTimeSlotEpisode? GetEpisode(int slot) => _episodesBySlot.TryGetValue(slot, out var ep) ? ep : null;

    public string ExportSummaryJson()
    {
        List<object> snapshot;
        lock (_stateLock)
        {
            snapshot = _roundSummaries.ToList();
        }
        var payload = new
        {
            schema = "csbot.freeze_time_c4_summary.v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            match_id = _matchId,
            total_rounds_summarized = snapshot.Count,
            teleport_events_observed = TeleportEventsObserved,
            rounds = snapshot
        };
        lock (_exportLock)
        {
            string tmpPath = _summaryPath + ".tmp";
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
            File.Move(tmpPath, _summaryPath, overwrite: true);
        }
        return _summaryPath;
    }

    public bool Flush(int timeoutMs = 2000)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        var barrier = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!_queue.TryAdd((null, barrier), Math.Min(250, Math.Max(10, timeoutMs))))
                return false;
            return barrier.Task.Wait(Math.Max(50, timeoutMs));
        }
        catch
        {
            return false;
        }
    }

    private void EmitEvent(
        string eventKind,
        int tick,
        float serverTime,
        int slot,
        string team,
        bool hasC4,
        float? px, float? py, float? pz,
        float? vx, float? vy, float? vz,
        string movementIntent,
        string winningWriter,
        string leaseOwner,
        string teleportCaller,
        bool tpHasPos, float? tpX, float? tpY, float? tpZ,
        bool tpHasAng,
        bool tpHasVel, float? tpVx, float? tpVy, float? tpVz,
        string objectiveState,
        float dispFromSpawn2D,
        float deltaPos2D,
        FreezeTimeMovementClassification classification)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        float speed2D = (vx.HasValue && vy.HasValue) ? MathF.Sqrt(vx.Value * vx.Value + vy.Value * vy.Value) : 0f;
        int roundId = Volatile.Read(ref _currentRoundId);
        int feTick = Volatile.Read(ref _roundFreezeEndTick);
        using var ms = new MemoryStream(384);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("schema", SchemaVersion);
            w.WriteString("match_id", _matchId);
            w.WriteNumber("round_id", roundId);
            w.WriteNumber("tick", tick);
            w.WriteNumber("server_time", SafeFinite(serverTime, 4));
            w.WriteNumber("round_freezetime_end_tick", feTick);
            w.WriteNumber("round_freezetime_end_time", SafeFinite(_roundFreezeEndTime, 4));
            w.WriteBoolean("is_freeze_time", _isFreezeTimeActive);
            w.WriteString("event_kind", eventKind);
            w.WriteNumber("slot", slot);
            w.WriteString("team", team ?? "");
            w.WriteBoolean("has_c4", hasC4);
            WriteNullableFloat(w, "pos_x", px);
            WriteNullableFloat(w, "pos_y", py);
            WriteNullableFloat(w, "pos_z", pz);
            WriteNullableFloat(w, "vel_x", vx);
            WriteNullableFloat(w, "vel_y", vy);
            WriteNullableFloat(w, "vel_z", vz);
            w.WriteNumber("speed_2d", SafeFinite(speed2D, 2));
            w.WriteString("movement_intent", movementIntent ?? "");
            w.WriteString("winning_writer", winningWriter ?? "");
            w.WriteString("lease_owner", leaseOwner ?? "");
            w.WriteString("teleport_caller", teleportCaller ?? "");
            w.WriteBoolean("teleport_has_pos", tpHasPos);
            WriteNullableFloat(w, "teleport_pos_x", tpX);
            WriteNullableFloat(w, "teleport_pos_y", tpY);
            WriteNullableFloat(w, "teleport_pos_z", tpZ);
            w.WriteBoolean("teleport_has_ang", tpHasAng);
            w.WriteBoolean("teleport_has_vel", tpHasVel);
            WriteNullableFloat(w, "teleport_vel_x", tpVx);
            WriteNullableFloat(w, "teleport_vel_y", tpVy);
            WriteNullableFloat(w, "teleport_vel_z", tpVz);
            w.WriteString("objective_state", objectiveState ?? "");
            w.WriteNumber("displacement_from_spawn_2d", SafeFinite(dispFromSpawn2D, 2));
            w.WriteNumber("delta_pos_2d", SafeFinite(deltaPos2D, 2));
            w.WriteString("classification", classification.ToString());
            w.WriteEndObject();
        }
        string line = Utf8NoBom.GetString(ms.ToArray());
        try
        {
            if (_queue.TryAdd((line, null)))
            {
                Interlocked.Increment(ref _enqueuedCount);
                return;
            }
        }
        catch { }
        Interlocked.Increment(ref _droppedCount);
    }

    private static float SafeFinite(float value, int decimals) =>
        float.IsFinite(value) ? MathF.Round(value, decimals) : 0f;

    private static void WriteNullableFloat(Utf8JsonWriter w, string name, float? value)
    {
        if (value.HasValue && float.IsFinite(value.Value))
            w.WriteNumber(name, MathF.Round(value.Value, 2));
        else
            w.WriteNull(name);
    }

    private void DrainLoop()
    {
        StreamWriter? writer = null;
        try
        {
            var fs = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 16384);
            writer = new StreamWriter(fs, Utf8NoBom, 16384) { AutoFlush = false };

            foreach (var (line, barrier) in _queue.GetConsumingEnumerable(_stopCts.Token))
            {
                if (line != null)
                {
                    try
                    {
                        writer.WriteLine(line);
                        Interlocked.Increment(ref _writtenCount);
                        if (_queue.Count == 0) writer.Flush();
                    }
                    catch
                    {
                        Interlocked.Increment(ref _writeErrorCount);
                    }
                }
                if (barrier != null)
                {
                    try { writer.Flush(); } catch { Interlocked.Increment(ref _writeErrorCount); }
                    barrier.TrySetResult(true);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { Interlocked.Increment(ref _writeErrorCount); }
        finally
        {
            if (writer != null)
            {
                try
                {
                    while (_queue.TryTake(out var rem))
                    {
                        if (rem.Line != null)
                        {
                            try
                            {
                                writer.WriteLine(rem.Line);
                                Interlocked.Increment(ref _writtenCount);
                            }
                            catch
                            {
                                Interlocked.Increment(ref _writeErrorCount);
                            }
                        }
                        rem.Barrier?.TrySetResult(true);
                    }
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                try { writer.Flush(); } catch { }
                try { writer.Dispose(); } catch { }
            }
        }
    }

    private static string SanitizeFileSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        }
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (ReferenceEquals(Volatile.Read(ref _activeInstance), this))
            Volatile.Write(ref _activeInstance, null);
        try { _queue.CompleteAdding(); } catch { }
        bool joined = false;
        try { joined = _writerThread.Join(2000); } catch { }
        try { _stopCts.Cancel(); } catch { }
        if (joined)
        {
            try { _stopCts.Dispose(); } catch { }
            try { _queue.Dispose(); } catch { }
        }
    }
}
