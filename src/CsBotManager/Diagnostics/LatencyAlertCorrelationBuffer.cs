using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace CsBotManager.Diagnostics;

/// <summary>
/// Amostra leve (struct valor, zero alocação por tick) para correlação temporal [-5s, +5s]
/// de alertas de latência (PERF-10).
/// NOTA: o plugin do servidor NÃO detecta a cor do HUD do cliente CS2; a correlação usa
/// timestamps UTC/monotônicos, marcador explícito do cliente ou spike severo do servidor.
/// </summary>
public readonly record struct LatencyCorrelationTickSample(
    double MonotonicMs,
    long UtcTicks,
    int RoundId,
    int ServerTick,
    double TickDurationMs,
    double EffectiveTickrateHz,
    double OnTickMs,
    double ArbitratorMs,
    double PosV4TrMs,
    double PosV4CtMs,
    double LocomotionMs,
    double MlMoveMs,
    int GcGen0Delta,
    int GcGen1Delta,
    int GcGen2Delta,
    double CpuPct,
    int ActiveBots,
    int NavEventsCount,
    int CombatEventsCount,
    int UtilityEventsCount,
    bool IsFreezeTime,
    int DeltaFromRoundStartTick,
    bool IsRoundStartTransition);

public sealed record PendingLatencyAlertWindow(
    string MarkerId,
    string Source,
    long TriggerUtcTicks,
    double TriggerMonotonicMs,
    long ClientUtcTicks,
    int RoundId,
    int TriggerServerTick,
    int FlushAfterServerTick,
    string Detail,
    LatencyCorrelationTickSample[] PreSamples);

/// <summary>
/// PERF-10: Buffer circular limitado (1024 ticks ≈ 16s @ 64 Hz) com snapshot assíncrono
/// da janela [-5s, +5s] em JSONL UTF-8 sem BOM. Máximo de 32 janelas por partida.
/// NÃO altera comportamento de jogo nem executa I/O síncrono por tick.
/// </summary>
public sealed class LatencyAlertCorrelationBuffer : IDisposable
{
    public const int RingCapacity = 1024;
    public const int PreWindowTicks = 320;   // ~5s @ 64 Hz
    public const int PostWindowTicks = 320;  // ~5s @ 64 Hz
    public const int MaxWindowsPerMatch = 32;
    public const int ReservedManualWindows = 8;
    public const int MaxAutoWindowsPerMatch = MaxWindowsPerMatch - ReservedManualWindows; // 24
    public const int MaxAutoWindowsPerRound = 1;
    public const double SevereServerSpikeMs = 31.25;
    public const double AutoTriggerCooldownMs = 10000.0;
    private const string SchemaVersion = "csbot.perf10_latency_window.v1";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly double InvFreqMs = 1000.0 / Stopwatch.Frequency;

    private readonly object _ringGate = new();
    private readonly LatencyCorrelationTickSample[] _ring = new LatencyCorrelationTickSample[RingCapacity];
    private int _writeIdx;
    private int _count;

    private readonly List<PendingLatencyAlertWindow> _pending = new(4);
    private readonly BlockingCollection<(PendingLatencyAlertWindow Win, LatencyCorrelationTickSample[] Post, int FlushTick)> _writerQueue = new(new ConcurrentQueue<(PendingLatencyAlertWindow, LatencyCorrelationTickSample[], int)>(), MaxWindowsPerMatch + 8);
    private readonly CancellationTokenSource _stopCts = new();
    private readonly Thread _writerThread;
    private readonly string _outputDir;
    private readonly string _filePath;
    private readonly string _markerFlagPath;
    private readonly string _matchId;
    private readonly long _epochStartTs = Stopwatch.GetTimestamp();

    private int _windowsTriggered;
    private int _autoWindowsTriggered;
    private int _manualWindowsTriggered;
    private int _roundStartTransitionSpikes;
    private readonly Dictionary<int, int> _autoWindowsByRound = new();
    private int _windowsWritten;
    private int _writeErrors;
    private int _disposed;
    private double _lastAutoTriggerMs = -100000.0;
    private string _lastMarkerFlagStamp = string.Empty;
    private volatile int _lastRoundId;
    private volatile int _lastServerTick;

    // Contadores por tick resetados após captura no RecordTick
    private int _navEventsTick;
    private int _combatEventsTick;
    private int _utilityEventsTick;

    public string MatchId => _matchId;
    public string FilePath => _filePath;
    public int WindowsTriggered => Volatile.Read(ref _windowsTriggered);
    public int AutoWindowsTriggered => Volatile.Read(ref _autoWindowsTriggered);
    public int ManualWindowsTriggered => Volatile.Read(ref _manualWindowsTriggered);
    public int RoundStartTransitionSpikes => Volatile.Read(ref _roundStartTransitionSpikes);
    public int AutoRoundsCoveredCount { get { lock (_ringGate) return _autoWindowsByRound.Count; } }
    public int WindowsWritten => Volatile.Read(ref _windowsWritten);
    public int WriteErrors => Volatile.Read(ref _writeErrors);
    public int SampleCount { get { lock (_ringGate) return _count; } }
    public bool DetectsClientHudColor => false;

    public LatencyAlertCorrelationBuffer(string outputDir, string matchId)
    {
        _outputDir = outputDir;
        _matchId = string.IsNullOrWhiteSpace(matchId) ? $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}" : matchId;
        Directory.CreateDirectory(outputDir);
        string safeMatchId = SanitizeFileSegment(_matchId);
        _filePath = Path.Combine(outputDir, $"perf10_latency_windows_{safeMatchId}.jsonl");
        _markerFlagPath = Path.Combine(outputDir, "perf10_marker.flag");
        _writerThread = new Thread(DrainLoop)
        {
            IsBackground = true,
            Name = "CsBot_Perf10LatencyWriter"
        };
        _writerThread.Start();
    }

    public void NotifyNavEvent() => Interlocked.Increment(ref _navEventsTick);
    public void NotifyCombatEvent() => Interlocked.Increment(ref _combatEventsTick);
    public void NotifyUtilityEvent() => Interlocked.Increment(ref _utilityEventsTick);

    public double CurrentMonotonicMs() => (Stopwatch.GetTimestamp() - _epochStartTs) * InvFreqMs;

    public void RecordTick(
        int roundId,
        int serverTick,
        double tickDurationMs,
        double onTickMs,
        double arbitratorMs,
        double posV4TrMs,
        double posV4CtMs,
        double locomotionMs,
        double mlMoveMs,
        int gc0Delta,
        int gc1Delta,
        int gc2Delta,
        double cpuPct,
        int activeBots,
        bool isFreezeTime,
        int deltaFromRoundStartTick,
        bool allowAutoTrigger = true,
        bool isRoundStartTransition = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        double monoMs = CurrentMonotonicMs();
        long utcTicks = DateTime.UtcNow.Ticks;
        double effHz = tickDurationMs > 0.1 ? Math.Min(256.0, 1000.0 / tickDurationMs) : 64.0;
        int navEv = Interlocked.Exchange(ref _navEventsTick, 0);
        int combEv = Interlocked.Exchange(ref _combatEventsTick, 0);
        int utilEv = Interlocked.Exchange(ref _utilityEventsTick, 0);

        var sample = new LatencyCorrelationTickSample(
            monoMs, utcTicks, roundId, serverTick,
            Math.Round(tickDurationMs, 3),
            Math.Round(effHz, 2),
            Math.Round(onTickMs, 3),
            Math.Round(arbitratorMs, 3),
            Math.Round(posV4TrMs, 3),
            Math.Round(posV4CtMs, 3),
            Math.Round(locomotionMs, 3),
            Math.Round(mlMoveMs, 3),
            gc0Delta, gc1Delta, gc2Delta,
            Math.Round(cpuPct, 2),
            activeBots, navEv, combEv, utilEv,
            isFreezeTime,
            deltaFromRoundStartTick,
            isRoundStartTransition);

        List<PendingLatencyAlertWindow>? readyToFlush = null;
        lock (_ringGate)
        {
            _ring[_writeIdx] = sample;
            _writeIdx = (_writeIdx + 1) & (RingCapacity - 1);
            if (_count < RingCapacity) _count++;

            if (_pending.Count > 0)
            {
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    if (serverTick >= _pending[i].FlushAfterServerTick)
                    {
                        readyToFlush ??= new List<PendingLatencyAlertWindow>(2);
                        readyToFlush.Add(_pending[i]);
                        _pending.RemoveAt(i);
                    }
                }
            }
        }

        if (readyToFlush != null)
        {
            for (int i = 0; i < readyToFlush.Count; i++)
            {
                EnqueueWindowSnapshot(readyToFlush[i], serverTick);
            }
        }

        // Captura automática estritamente limitada em spikes severos (> 31.25ms, cooldown 10s, 1/round, 24 auto + 8 manuais = 32 total).
        // Spikes dentro da janela de transicao de EventRoundStart (reset de entidades da engine) continuam gravados no ring buffer
        // e contabilizados em RoundStartTransitionSpikes, mas nao consomem a unica janela automatica do round para preservar captura em combate vivo.
        if (allowAutoTrigger && isRoundStartTransition && tickDurationMs > SevereServerSpikeMs)
        {
            Interlocked.Increment(ref _roundStartTransitionSpikes);
        }
        if (allowAutoTrigger && !isRoundStartTransition && tickDurationMs > SevereServerSpikeMs)
        {
            bool canAuto;
            lock (_ringGate)
            {
                canAuto = (monoMs - _lastAutoTriggerMs) >= AutoTriggerCooldownMs
                    && _autoWindowsTriggered < MaxAutoWindowsPerMatch
                    && _autoWindowsByRound.GetValueOrDefault(roundId) < MaxAutoWindowsPerRound;
                if (canAuto)
                {
                    _lastAutoTriggerMs = monoMs;
                }
            }
            if (canAuto)
            {
                bool fired = TriggerAlertWindow(
                    markerId: $"auto_srv_{serverTick}",
                    source: "SERVER_SEVERE_TICK_SPIKE",
                    clientUtcTicks: 0L,
                    roundId: roundId,
                    serverTick: serverTick,
                    detail: $"tick_duration_ms={tickDurationMs:F2}>={SevereServerSpikeMs:F2}",
                    flushImmediately: false,
                    isAutoTrigger: true);
                if (!fired)
                {
                    lock (_ringGate)
                    {
                        _lastAutoTriggerMs = -100000.0;
                    }
                }
            }
        }

        _lastRoundId = roundId;
        _lastServerTick = serverTick;
        // Polling de perf10_marker.flag ocorre exclusivamente na thread de fundo (DrainLoop),
        // mantendo ZERO syscalls de filesystem em OnTick.
    }

    public bool TriggerAlertWindow(
        string markerId,
        string source,
        long clientUtcTicks,
        int roundId,
        int serverTick,
        string detail,
        bool flushImmediately = false,
        bool isAutoTrigger = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;

        LatencyCorrelationTickSample[] pre;
        double monoMs = CurrentMonotonicMs();
        long utcTicks = DateTime.UtcNow.Ticks;
        string safeId = string.IsNullOrWhiteSpace(markerId) ? $"mark_{utcTicks}" : markerId.Trim();

        lock (_ringGate)
        {
            if (_windowsTriggered >= MaxWindowsPerMatch)
                return false;
            if (isAutoTrigger)
            {
                if (_autoWindowsTriggered >= MaxAutoWindowsPerMatch)
                    return false;
                if (_autoWindowsByRound.GetValueOrDefault(roundId) >= MaxAutoWindowsPerRound)
                    return false;
                _autoWindowsTriggered++;
                _autoWindowsByRound[roundId] = _autoWindowsByRound.GetValueOrDefault(roundId) + 1;
            }
            else
            {
                _manualWindowsTriggered++;
            }
            Interlocked.Increment(ref _windowsTriggered);

            pre = SnapshotRecentUnsafe(PreWindowTicks);
            if (!flushImmediately)
            {
                _pending.Add(new PendingLatencyAlertWindow(
                    safeId,
                    source ?? "MANUAL_MARKER",
                    utcTicks,
                    monoMs,
                    clientUtcTicks,
                    roundId,
                    serverTick,
                    serverTick + PostWindowTicks,
                    detail ?? string.Empty,
                    pre));
            }
        }

        if (flushImmediately)
        {
            var win = new PendingLatencyAlertWindow(
                safeId, source ?? "MANUAL_MARKER", utcTicks, monoMs, clientUtcTicks,
                roundId, serverTick, serverTick, detail ?? string.Empty, pre);
            EnqueueWindowSnapshot(win, serverTick);
        }
        return true;
    }

    public void FlushPendingNow(int currentServerTick)
    {
        List<PendingLatencyAlertWindow> copy;
        lock (_ringGate)
        {
            if (_pending.Count == 0) return;
            copy = new List<PendingLatencyAlertWindow>(_pending);
            _pending.Clear();
        }
        for (int i = 0; i < copy.Count; i++)
        {
            EnqueueWindowSnapshot(copy[i], currentServerTick);
        }
    }

    private void CheckExternalMarkerFlag(int roundId, int serverTick)
    {
        try
        {
            if (!File.Exists(_markerFlagPath)) return;
            var fi = new FileInfo(_markerFlagPath);
            string stamp = $"{fi.LastWriteTimeUtc.Ticks}:{fi.Length}";
            if (stamp == _lastMarkerFlagStamp) return;
            _lastMarkerFlagStamp = stamp;
            string raw = File.ReadAllText(_markerFlagPath).Trim();
            long clientUtc = 0L;
            string detail = raw;
            if (raw.StartsWith("{", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("client_utc_ticks", out var cEl) && cEl.TryGetInt64(out long cTicks))
                    clientUtc = cTicks;
                if (doc.RootElement.TryGetProperty("detail", out var dEl))
                    detail = dEl.GetString() ?? string.Empty;
            }
            TriggerAlertWindow($"flag_{serverTick}", "EXTERNAL_CLIENT_FLAG", clientUtc, roundId, serverTick, detail);
        }
        catch
        {
            // Nunca impactar OnTick.
        }
    }

    private LatencyCorrelationTickSample[] SnapshotRecentUnsafe(int maxCount)
    {
        int n = Math.Min(_count, Math.Max(1, maxCount));
        var arr = new LatencyCorrelationTickSample[n];
        int start = (_writeIdx - n + RingCapacity) & (RingCapacity - 1);
        for (int i = 0; i < n; i++)
        {
            arr[i] = _ring[(start + i) & (RingCapacity - 1)];
        }
        return arr;
    }

    private void EnqueueWindowSnapshot(PendingLatencyAlertWindow win, int flushServerTick)
    {
        LatencyCorrelationTickSample[] post;
        lock (_ringGate)
        {
            var list = new List<LatencyCorrelationTickSample>(Math.Min(_count, PostWindowTicks));
            int start = (_writeIdx - _count + RingCapacity) & (RingCapacity - 1);
            for (int i = 0; i < _count; i++)
            {
                var s = _ring[(start + i) & (RingCapacity - 1)];
                if (s.ServerTick > win.TriggerServerTick && s.ServerTick <= win.FlushAfterServerTick)
                {
                    list.Add(s);
                }
            }
            post = list.ToArray();
        }

        try
        {
            _writerQueue.TryAdd((win, post, flushServerTick));
        }
        catch
        {
            Interlocked.Increment(ref _writeErrors);
        }
    }

    private string SerializeWindow(PendingLatencyAlertWindow win, LatencyCorrelationTickSample[] post, int flushServerTick)
    {
        using var ms = new MemoryStream(4096);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("schema", SchemaVersion);
            w.WriteString("match_id", _matchId);
            w.WriteString("marker_id", win.MarkerId);
            w.WriteString("source", win.Source);
            w.WriteBoolean("detects_client_hud_color", false);
            w.WriteNumber("round_id", win.RoundId);
            w.WriteNumber("trigger_server_tick", win.TriggerServerTick);
            w.WriteNumber("flush_server_tick", flushServerTick);
            w.WriteNumber("trigger_utc_ticks", win.TriggerUtcTicks);
            w.WriteNumber("trigger_monotonic_ms", Math.Round(win.TriggerMonotonicMs, 3));
            w.WriteNumber("client_utc_ticks", win.ClientUtcTicks);
            w.WriteString("detail", win.Detail);
            w.WriteNumber("pre_count", win.PreSamples.Length);
            w.WriteNumber("post_count", post.Length);
            w.WritePropertyName("pre_samples");
            WriteSamplesArray(w, win.PreSamples);
            w.WritePropertyName("post_samples");
            WriteSamplesArray(w, post);
            w.WriteEndObject();
        }
        return Utf8NoBom.GetString(ms.ToArray());
    }

    private static void WriteSamplesArray(Utf8JsonWriter w, LatencyCorrelationTickSample[] samples)
    {
        w.WriteStartArray();
        for (int i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            w.WriteStartObject();
            w.WriteNumber("t_ms", s.MonotonicMs);
            w.WriteNumber("utc", s.UtcTicks);
            w.WriteNumber("r", s.RoundId);
            w.WriteNumber("tk", s.ServerTick);
            w.WriteNumber("dt", s.TickDurationMs);
            w.WriteNumber("hz", s.EffectiveTickrateHz);
            w.WriteNumber("ot", s.OnTickMs);
            w.WriteNumber("arb", s.ArbitratorMs);
            w.WriteNumber("v4tr", s.PosV4TrMs);
            w.WriteNumber("v4ct", s.PosV4CtMs);
            w.WriteNumber("loc", s.LocomotionMs);
            w.WriteNumber("ml", s.MlMoveMs);
            w.WriteNumber("g0", s.GcGen0Delta);
            w.WriteNumber("g1", s.GcGen1Delta);
            w.WriteNumber("g2", s.GcGen2Delta);
            w.WriteNumber("cpu", s.CpuPct);
            w.WriteNumber("bots", s.ActiveBots);
            w.WriteNumber("nav", s.NavEventsCount);
            w.WriteNumber("cmb", s.CombatEventsCount);
            w.WriteNumber("utl", s.UtilityEventsCount);
            w.WriteBoolean("frz", s.IsFreezeTime);
            w.WriteNumber("d_rstart", s.DeltaFromRoundStartTick);
            w.WriteBoolean("rst", s.IsRoundStartTransition);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private void DrainLoop()
    {
        StreamWriter? writer = null;
        try
        {
            var fs = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 16384);
            writer = new StreamWriter(fs, Utf8NoBom, 16384) { AutoFlush = false };
            while (!_stopCts.IsCancellationRequested)
            {
                if (_writerQueue.TryTake(out var item, 500, _stopCts.Token))
                {
                    try
                    {
                        string line = SerializeWindow(item.Win, item.Post, item.FlushTick);
                        writer.WriteLine(line);
                        writer.Flush();
                        Interlocked.Increment(ref _windowsWritten);
                    }
                    catch
                    {
                        Interlocked.Increment(ref _writeErrors);
                    }
                }
                else
                {
                    if (_writerQueue.IsCompleted) break;
                    CheckExternalMarkerFlag(_lastRoundId, _lastServerTick);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            Interlocked.Increment(ref _writeErrors);
        }
        finally
        {
            if (writer != null)
            {
                try
                {
                    while (_writerQueue.TryTake(out var rem))
                    {
                        string line = SerializeWindow(rem.Win, rem.Post, rem.FlushTick);
                        writer.WriteLine(line);
                        Interlocked.Increment(ref _windowsWritten);
                    }
                    writer.Flush();
                }
                catch { }
                try { writer.Dispose(); } catch { }
            }
        }
    }

    private static string SanitizeFileSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _writerQueue.CompleteAdding(); } catch { }
        try
        {
            if (!_writerThread.Join(1500))
            {
                _stopCts.Cancel();
                _writerThread.Join(500);
            }
        }
        catch { }
        try { _writerQueue.Dispose(); } catch { }
        try { _stopCts.Dispose(); } catch { }
    }
}
