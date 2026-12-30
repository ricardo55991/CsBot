using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CsBotManager.Telemetry;

public enum DecisionTraceStage
{
    DECISION = 0,
    INTENT = 1,
    AUTHORITY = 2,
    PHYSICAL_ACTION = 3,
    RESULT = 4
}

public enum DecisionTraceSubsystem
{
    IGL = 0,
    POSITIONING_V4_TR = 1,
    POSITIONING_V4_CT = 2,
    MOVEMENT_ARBITRATOR = 3,
    MLMOVE = 4,
    NAVMESH_RECOVERY = 5,
    COMBAT = 6,
    UTILITY = 7,
    OBJECTIVE_C4 = 8,
    LEASE_AUTHORITY = 9
}

public sealed record DecisionTraceEvent(
    string MatchId,
    int RoundId,
    int Tick,
    float ServerTime,
    int Slot,
    string Team,
    bool HasC4,
    DecisionTraceStage Stage,
    DecisionTraceSubsystem Subsystem,
    string CorrelationId,
    string IntentSource,
    string WinningWriter,
    string LeaseOwner,
    string ActionKind,
    string ResultStatus,
    string Detail);

public sealed record DecisionTraceSemanticSnapshot(
    long EnqueuedCount,
    long WrittenCount,
    long DroppedCount,
    long DedupSkippedCount,
    long WriteErrorCount,
    Dictionary<string, long> StageCounts,
    Dictionary<string, long> StageSubsystemCounts);

/// <summary>
/// OBS-01: Logger assíncrono não-bloqueante (padrão PERF-01) para reconstrução causal
/// DECISION -> INTENT -> AUTHORITY -> PHYSICAL_ACTION -> RESULT.
/// Zero I/O síncrono por tick; UTF-8 sem BOM; filtro anti-spam por transição de assinatura.
/// </summary>
public sealed class DecisionTraceAuditLogger : IDisposable
{
    public const int DefaultQueueCapacity = 4096;
    private const string SchemaVersion = "csbot.decision_trace.v1";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> _queue;
    private readonly ConcurrentDictionary<(int Slot, DecisionTraceStage Stage, DecisionTraceSubsystem Subsystem, string IntentSource, string ActionKind), string> _lastSignatureBySlot = new();
    private readonly string _filePath;
    private readonly string _matchId;
    private readonly Thread _writerThread;
    private readonly CancellationTokenSource _stopCts = new();
    private int _disposed;
    private long _enqueuedCount;
    private long _writtenCount;
    private long _droppedCount;
    private long _dedupSkippedCount;
    private long _writeErrorCount;
    private readonly ConcurrentDictionary<DecisionTraceStage, long> _stageCounts = new();
    private readonly ConcurrentDictionary<string, long> _stageSubsystemCounts = new(StringComparer.Ordinal);

    public string MatchId => _matchId;
    public string FilePath => _filePath;
    public long EnqueuedCount => Interlocked.Read(ref _enqueuedCount);
    public long WrittenCount => Interlocked.Read(ref _writtenCount);
    public long DroppedCount => Interlocked.Read(ref _droppedCount);
    public long DedupSkippedCount => Interlocked.Read(ref _dedupSkippedCount);
    public long WriteErrorCount => Interlocked.Read(ref _writeErrorCount);

    public DecisionTraceAuditLogger(string outputDir, string matchId, int queueCapacity = DefaultQueueCapacity)
    {
        _matchId = string.IsNullOrWhiteSpace(matchId) ? $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}" : matchId;
        Directory.CreateDirectory(outputDir);
        string safeMatchId = SanitizeFileSegment(_matchId);
        _filePath = Path.Combine(outputDir, $"decision_trace_audit_{safeMatchId}.jsonl");
        _queue = new BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)>(Math.Max(64, queueCapacity));
        _writerThread = new Thread(DrainLoop)
        {
            IsBackground = true,
            Name = "CsBot_DecisionTraceWriter"
        };
        _writerThread.Start();
    }

    public void ResetSlotSignatures() => _lastSignatureBySlot.Clear();

    /// <summary>
    /// Enfileira um evento sem bloquear o thread principal. Quando <paramref name="dedupByTransition"/>
    /// for true, suprime emissões repetidas se a assinatura (stage/subsystem/intent/writer/lease/action/result)
    /// do slot não tiver mudado desde a última emissão.
    /// </summary>
    public bool Record(
        int roundId,
        int tick,
        float serverTime,
        int slot,
        string team,
        bool hasC4,
        DecisionTraceStage stage,
        DecisionTraceSubsystem subsystem,
        string correlationId,
        string intentSource,
        string winningWriter,
        string leaseOwner,
        string actionKind,
        string resultStatus,
        string detail,
        bool dedupByTransition = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;

        if (dedupByTransition)
        {
            var dedupKey = (slot, stage, subsystem, intentSource ?? string.Empty, actionKind ?? string.Empty);
            string sig = $"{winningWriter}|{leaseOwner}|{resultStatus}|{hasC4}";
            if (_lastSignatureBySlot.TryGetValue(dedupKey, out string? prev) && string.Equals(prev, sig, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _dedupSkippedCount);
                return false;
            }
            _lastSignatureBySlot[dedupKey] = sig;
        }

        _stageCounts.AddOrUpdate(stage, 1, static (_, v) => v + 1);
        _stageSubsystemCounts.AddOrUpdate($"{stage}:{subsystem}", 1, static (_, v) => v + 1);

        string line = SerializeLine(new DecisionTraceEvent(
            _matchId,
            roundId,
            tick,
            MathF.Round(serverTime, 4),
            slot,
            team ?? string.Empty,
            hasC4,
            stage,
            subsystem,
            correlationId ?? string.Empty,
            intentSource ?? string.Empty,
            winningWriter ?? string.Empty,
            leaseOwner ?? string.Empty,
            actionKind ?? string.Empty,
            resultStatus ?? string.Empty,
            detail ?? string.Empty));

        return EnqueueRawLine(line);
    }

    public bool EnqueueRawLine(string jsonLine)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        try
        {
            if (_queue.TryAdd((jsonLine, null)))
            {
                Interlocked.Increment(ref _enqueuedCount);
                return true;
            }
        }
        catch (Exception)
        {
            // Fila completada, descartada ou encerrada em teardown.
        }
        Interlocked.Increment(ref _droppedCount);
        return false;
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
        catch (OperationCanceledException)
        {
            // Encerramento solicitado.
        }
        catch
        {
            Interlocked.Increment(ref _writeErrorCount);
        }
        finally
        {
            // Drena itens remanescentes se a fila foi completada sem cancelamento.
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

    private static string SerializeLine(DecisionTraceEvent ev)
    {
        using var ms = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("schema", SchemaVersion);
            w.WriteString("match_id", ev.MatchId);
            w.WriteNumber("round_id", ev.RoundId);
            w.WriteNumber("tick", ev.Tick);
            w.WriteNumber("server_time", float.IsFinite(ev.ServerTime) ? MathF.Round(ev.ServerTime, 4) : 0f);
            w.WriteNumber("slot", ev.Slot);
            w.WriteString("team", ev.Team);
            w.WriteBoolean("has_c4", ev.HasC4);
            w.WriteString("stage", ev.Stage.ToString());
            w.WriteString("subsystem", ev.Subsystem.ToString());
            w.WriteString("correlation_id", ev.CorrelationId);
            w.WriteString("intent_source", ev.IntentSource);
            w.WriteString("winning_writer", ev.WinningWriter);
            w.WriteString("lease_owner", ev.LeaseOwner);
            w.WriteString("action_kind", ev.ActionKind);
            w.WriteString("result_status", ev.ResultStatus);
            w.WriteString("detail", ev.Detail);
            w.WriteEndObject();
        }
        return Utf8NoBom.GetString(ms.ToArray());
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

    public DecisionTraceSemanticSnapshot GetSemanticSnapshot()
    {
        var stageCounts = _stageCounts
            .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.Ordinal);
        var stageSubsystemCounts = new Dictionary<string, long>(_stageSubsystemCounts, StringComparer.Ordinal);
        return new DecisionTraceSemanticSnapshot(
            EnqueuedCount: Interlocked.Read(ref _enqueuedCount),
            WrittenCount: Interlocked.Read(ref _writtenCount),
            DroppedCount: Interlocked.Read(ref _droppedCount),
            DedupSkippedCount: Interlocked.Read(ref _dedupSkippedCount),
            WriteErrorCount: Interlocked.Read(ref _writeErrorCount),
            StageCounts: stageCounts,
            StageSubsystemCounts: stageSubsystemCounts);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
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
