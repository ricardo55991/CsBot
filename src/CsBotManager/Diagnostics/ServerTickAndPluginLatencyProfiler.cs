using System.Diagnostics;
using System.Text.Json;
using CsBotManager.Serialization;

namespace CsBotManager.Diagnostics;

public enum LatencyComponentId
{
    OnTickTotal = 0,
    UtilityThrowCoordinator = 1,
    PositioningV4Tr = 2,
    PositioningV4Ct = 3,
    OpeningRouteAndShadow = 4,
    UtilityTaskCoordinatorSchedule = 5,
    MobilityController = 6,
    CombatAdapter = 7,
    PacingController = 8,
    BotLocomotionDriverTotal = 9,
    UtilityTaskCoordinatorOnTick = 10,
    MicroMoveEngineOnTick = 11,
    BotLocomotionDriverNavAndObjectives = 12,
    MovementArbitratorResolveAndApply = 13,
    PerceptionAndIntelService = 14,
    RadarTelemetryService = 15,
    OnRoundEndAuditExport = 16,
    Count = 17
}

public sealed record LatencyStatsSummary(
    string Name,
    string Thread,
    long CallsTotal,
    double CallsPerTick,
    double TotalMs,
    double MeanMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    int SampleCount);

public sealed record ServerTickSpikeSample(
    int GameTick,
    double WallDeltaMs,
    double OnTickPluginMs,
    double MlMoveMs,
    int GcGen0Delta,
    int GcGen1Delta,
    int GcGen2Delta,
    int ActiveBots);

/// <summary>
/// Profiler leve com zero alocações no hot path (ring buffers pré-alocados) para medir:
/// - Duração real entre ticks do servidor CS2 (wall time) vs budget nominal (15.625 ms @ 64 Hz)
/// - Tempo de CPU do processo vs wall time
/// - Duração de cada subcomponente do CsBotManager na thread principal
/// - Correlação de spikes com GC e inferências MLMOVE
/// </summary>
public sealed class ServerTickAndPluginLatencyProfiler
{
    private const int RingCapacity = 16384;
    private const int ComponentCount = (int)LatencyComponentId.Count;

    private static readonly string[] ComponentNames =
    {
        "OnTick_Total",
        "UtilityThrowCoordinator",
        "PositioningV4_TR",
        "PositioningV4_CT",
        "OpeningRouteAndShadow",
        "UtilityTaskCoordinator_Schedule",
        "MobilityController",
        "CombatAdapter",
        "PacingController",
        "BotLocomotionDriver_Total",
        "UtilityTaskCoordinator_OnTick",
        "MicroMoveEngine_OnTick",
        "BotLocomotionDriver_NavAndObjectives",
        "MovementArbitrator_ResolveAndApply",
        "PerceptionAndIntelService",
        "RadarTelemetryService",
        "OnRoundEnd_AuditExport"
    };

    private static readonly double InvFreqMs = 1000.0 / Stopwatch.Frequency;

    private readonly object _exportGate = new();
    private readonly double[] _tickDeltaRing = new double[RingCapacity];
    private int _tickDeltaWriteIdx;
    private int _tickDeltaCount;

    private readonly double[][] _compRings = new double[ComponentCount][];
    private readonly int[] _compWriteIdx = new int[ComponentCount];
    private readonly int[] _compSampleCount = new int[ComponentCount];
    private readonly long[] _compCallsTotal = new long[ComponentCount];
    private readonly double[] _compTotalMs = new double[ComponentCount];
    private readonly double[] _compMaxMs = new double[ComponentCount];

    private readonly ServerTickSpikeSample[] _spikes = new ServerTickSpikeSample[128];
    private int _spikeWriteIdx;
    private int _spikeCount;

    private long _lastTickEnterTimestamp;
    private double _lastTickDeltaMs;
    private readonly double[] _lastComponentMs = new double[ComponentCount];
    private int _lastGc0Delta;
    private int _lastGc1Delta;
    private int _lastGc2Delta;
    private double _lastCpuPct;
    private long _totalTicksObserved;
    private long _ticksOverBudget;
    private long _ticksOver20Ms;
    private long _ticksOver31_25Ms;
    private double _accumulatedOverrunMs;
    private double _tickDeltaSumMs;
    private double _tickDeltaMaxMs;

    private double _nominalTickIntervalSec = 1.0 / 64.0;
    private double _tickBudgetMs = 15.625;
    private double _lastOnTickPluginMs;
    private double _lastMlMoveMs;
    private int _lastGameTick;
    private int _activeBotsLast;
    private int _activeBotsSum;
    private int _activeBotsSamples;

    private long _sessionStartWallTs;
    private TimeSpan _sessionStartCpuTime;
    private int _startGc0;
    private int _startGc1;
    private int _startGc2;
    private int _prevGc0;
    private int _prevGc1;
    private int _prevGc2;
    private long _peakManagedBytes;
    private long _managedBytesSum;
    private int _managedBytesSamples;
    private double _cpuTimeDeltaTotalMs;
    private double _cpuSampleWallTotalMs;
    private long _lastCpuSampleWallTs;
    private TimeSpan _lastCpuSampleProcTime;
    private long _profilerSelfOverheadTicks;

    public string BenchMode { get; private set; } = "standard";
    public string BuildDllSha256 { get; set; } = string.Empty;
    public long TotalTicksObserved => _totalTicksObserved;
    public double TickBudgetMs => _tickBudgetMs;
    public double NominalTickrateHz => _nominalTickIntervalSec > 1e-6 ? 1.0 / _nominalTickIntervalSec : 64.0;
    public double LastTickDeltaMs => _lastTickDeltaMs;
    public int LastGc0Delta => _lastGc0Delta;
    public int LastGc1Delta => _lastGc1Delta;
    public int LastGc2Delta => _lastGc2Delta;
    public double LastCpuPct => _lastCpuPct;
    public double GetLastComponentMs(LatencyComponentId id)
    {
        int idx = (int)id;
        return (uint)idx < ComponentCount ? _lastComponentMs[idx] : 0.0;
    }

    public ServerTickAndPluginLatencyProfiler()
    {
        for (int i = 0; i < ComponentCount; i++)
        {
            _compRings[i] = new double[RingCapacity];
        }
        Reset("standard", 1.0 / 64.0);
    }

    public void Reset(string benchMode, double tickIntervalSec)
    {
        lock (_exportGate)
        {
            BenchMode = string.IsNullOrWhiteSpace(benchMode) ? "standard" : benchMode.Trim().ToLowerInvariant();
            _nominalTickIntervalSec = (tickIntervalSec > 0.001 && tickIntervalSec < 0.2) ? tickIntervalSec : (1.0 / 64.0);
            _tickBudgetMs = _nominalTickIntervalSec * 1000.0;

            _tickDeltaWriteIdx = 0;
            _tickDeltaCount = 0;
            _lastTickEnterTimestamp = 0;
            _totalTicksObserved = 0;
            _ticksOverBudget = 0;
            _ticksOver20Ms = 0;
            _ticksOver31_25Ms = 0;
            _accumulatedOverrunMs = 0;
            _tickDeltaSumMs = 0;
            _tickDeltaMaxMs = 0;

            for (int i = 0; i < ComponentCount; i++)
            {
                _compWriteIdx[i] = 0;
                _compSampleCount[i] = 0;
                _compCallsTotal[i] = 0;
                _compTotalMs[i] = 0;
                _compMaxMs[i] = 0;
            }

            _spikeWriteIdx = 0;
            _spikeCount = 0;
            _lastOnTickPluginMs = 0;
            _lastMlMoveMs = 0;
            _lastGameTick = 0;
            _activeBotsLast = 0;
            _activeBotsSum = 0;
            _activeBotsSamples = 0;

            _sessionStartWallTs = Stopwatch.GetTimestamp();
            _lastCpuSampleWallTs = _sessionStartWallTs;
            try
            {
                _sessionStartCpuTime = Process.GetCurrentProcess().TotalProcessorTime;
                _lastCpuSampleProcTime = _sessionStartCpuTime;
            }
            catch
            {
                _sessionStartCpuTime = TimeSpan.Zero;
                _lastCpuSampleProcTime = TimeSpan.Zero;
            }

            _startGc0 = _prevGc0 = GC.CollectionCount(0);
            _startGc1 = _prevGc1 = GC.CollectionCount(1);
            _startGc2 = _prevGc2 = GC.CollectionCount(2);
            _peakManagedBytes = GC.GetTotalMemory(false);
            _managedBytesSum = _peakManagedBytes;
            _managedBytesSamples = 1;
            _cpuTimeDeltaTotalMs = 0;
            _cpuSampleWallTotalMs = 0;
            _profilerSelfOverheadTicks = 0;
        }
    }

    public long BeginSpan() => Stopwatch.GetTimestamp();

    public double EndSpan(LatencyComponentId id, long startTimestamp)
    {
        long endTs = Stopwatch.GetTimestamp();
        double ms = (endTs - startTimestamp) * InvFreqMs;
        RecordComponentSample(id, ms);
        return ms;
    }

    public void RecordComponentSample(LatencyComponentId id, double ms)
    {
        int idx = (int)id;
        if ((uint)idx >= ComponentCount) return;

        int w = _compWriteIdx[idx];
        _compRings[idx][w] = ms;
        _compWriteIdx[idx] = (w + 1) & (RingCapacity - 1);
        if (_compSampleCount[idx] < RingCapacity) _compSampleCount[idx]++;
        _compCallsTotal[idx]++;
        _compTotalMs[idx] += ms;
        _lastComponentMs[idx] = ms;
        if (ms > _compMaxMs[idx]) _compMaxMs[idx] = ms;

        if (id == LatencyComponentId.OnTickTotal)
        {
            _lastOnTickPluginMs = ms;
        }
        else if (id == LatencyComponentId.MicroMoveEngineOnTick)
        {
            _lastMlMoveMs = ms;
        }
    }

    public void SetLastMlMoveInferenceMs(double ms)
    {
        _lastMlMoveMs = ms;
    }

    public long OnServerTickEnter(int gameTick, int activeBots)
    {
        long enterTs = Stopwatch.GetTimestamp();
        _activeBotsLast = activeBots;
        _lastGameTick = gameTick;

        if (_lastTickEnterTimestamp > 0)
        {
            double deltaMs = (enterTs - _lastTickEnterTimestamp) * InvFreqMs;
            // Descarta pausas de transição de mapa > 5s para não poluir P99/Mean
            if (deltaMs > 0.0 && deltaMs < 5000.0)
            {
                int w = _tickDeltaWriteIdx;
                _tickDeltaRing[w] = deltaMs;
                _tickDeltaWriteIdx = (w + 1) & (RingCapacity - 1);
                if (_tickDeltaCount < RingCapacity) _tickDeltaCount++;

                _totalTicksObserved++;
                _lastTickDeltaMs = deltaMs;
                _tickDeltaSumMs += deltaMs;
                if (deltaMs > _tickDeltaMaxMs) _tickDeltaMaxMs = deltaMs;

                if (deltaMs > _tickBudgetMs)
                {
                    _ticksOverBudget++;
                    _accumulatedOverrunMs += (deltaMs - _tickBudgetMs);
                }
                if (deltaMs > 20.0) _ticksOver20Ms++;
                if (deltaMs > 31.25) _ticksOver31_25Ms++;

                int g0 = GC.CollectionCount(0);
                int g1 = GC.CollectionCount(1);
                int g2 = GC.CollectionCount(2);
                int d0 = g0 - _prevGc0;
                int d1 = g1 - _prevGc1;
                int d2 = g2 - _prevGc2;
                _prevGc0 = g0;
                _prevGc1 = g1;
                _prevGc2 = g2;
                _lastGc0Delta = d0;
                _lastGc1Delta = d1;
                _lastGc2Delta = d2;

                if (deltaMs > 24.0 || d2 > 0)
                {
                    _spikes[_spikeWriteIdx] = new ServerTickSpikeSample(
                        gameTick,
                        Math.Round(deltaMs, 3),
                        Math.Round(_lastOnTickPluginMs, 3),
                        Math.Round(_lastMlMoveMs, 3),
                        d0, d1, d2,
                        activeBots);
                    _spikeWriteIdx = (_spikeWriteIdx + 1) & 127;
                    if (_spikeCount < 128) _spikeCount++;
                }

                if ((_totalTicksObserved & 63) == 0)
                {
                    SampleSystemTelemetry(enterTs, activeBots);
                }
            }
        }

        _lastTickEnterTimestamp = enterTs;
        _profilerSelfOverheadTicks += (Stopwatch.GetTimestamp() - enterTs);
        return enterTs;
    }

    private void SampleSystemTelemetry(long nowTs, int activeBots)
    {
        _activeBotsSum += activeBots;
        _activeBotsSamples++;

        long mem = GC.GetTotalMemory(false);
        if (mem > _peakManagedBytes) _peakManagedBytes = mem;
        _managedBytesSum += mem;
        _managedBytesSamples++;

        double wallMs = (nowTs - _lastCpuSampleWallTs) * InvFreqMs;
        if (wallMs >= 100.0)
        {
            try
            {
                var curCpu = Process.GetCurrentProcess().TotalProcessorTime;
                double cpuMs = (curCpu - _lastCpuSampleProcTime).TotalMilliseconds;
                _cpuTimeDeltaTotalMs += Math.Max(0.0, cpuMs);
                _cpuSampleWallTotalMs += wallMs;
                _lastCpuPct = wallMs > 0.1 ? (cpuMs / wallMs) * 100.0 : 0.0;
                _lastCpuSampleProcTime = curCpu;
            }
            catch { }
            _lastCpuSampleWallTs = nowTs;
        }
    }

    public static LatencyStatsSummary ComputeStats(
        string name,
        string thread,
        double[] ring,
        int sampleCount,
        long callsTotal,
        double totalMs,
        double maxMs,
        long totalTicks)
    {
        if (sampleCount <= 0)
        {
            return new LatencyStatsSummary(name, thread, callsTotal, 0.0, Math.Round(totalMs, 3), 0.0, 0.0, 0.0, 0.0, Math.Round(maxMs, 3), 0);
        }

        var copy = new double[sampleCount];
        Array.Copy(ring, copy, sampleCount);
        Array.Sort(copy);

        double p50 = copy[Math.Min(sampleCount - 1, sampleCount / 2)];
        double p95 = copy[Math.Min(sampleCount - 1, (int)(sampleCount * 0.95))];
        double p99 = copy[Math.Min(sampleCount - 1, (int)(sampleCount * 0.99))];
        double mean = callsTotal > 0 ? (totalMs / callsTotal) : 0.0;
        double cpt = totalTicks > 0 ? ((double)callsTotal / totalTicks) : 0.0;

        return new LatencyStatsSummary(
            name,
            thread,
            callsTotal,
            Math.Round(cpt, 4),
            Math.Round(totalMs, 3),
            Math.Round(mean, 4),
            Math.Round(p50, 4),
            Math.Round(p95, 4),
            Math.Round(p99, 4),
            Math.Round(maxMs, 4),
            sampleCount);
    }

    public (string TickPath, string ComponentPath) ExportAuditJson(string outputDir, string? tagSuffix = null)
    {
        Directory.CreateDirectory(outputDir);
        string suffix = string.IsNullOrWhiteSpace(tagSuffix) ? string.Empty : $"_{tagSuffix.Trim().ToLowerInvariant()}";
        string tickPath = Path.Combine(outputDir, $"server_tick_latency_audit{suffix}.json");
        string compPath = Path.Combine(outputDir, $"csbot_component_latency_audit{suffix}.json");

        lock (_exportGate)
        {
            double wallSessionSec = Math.Max(0.001, (Stopwatch.GetTimestamp() - _sessionStartWallTs) / (double)Stopwatch.Frequency);
            double effectiveTickrate = _totalTicksObserved / wallSessionSec;
            double avgBots = _activeBotsSamples > 0 ? (double)_activeBotsSum / _activeBotsSamples : _activeBotsLast;
            double avgManagedMb = _managedBytesSamples > 0 ? (_managedBytesSum / (double)_managedBytesSamples) / (1024.0 * 1024.0) : 0.0;
            double peakManagedMb = _peakManagedBytes / (1024.0 * 1024.0);
            int gc0Delta = GC.CollectionCount(0) - _startGc0;
            int gc1Delta = GC.CollectionCount(1) - _startGc1;
            int gc2Delta = GC.CollectionCount(2) - _startGc2;
            double cpuCoresEquiv = _cpuSampleWallTotalMs > 0.0 ? (_cpuTimeDeltaTotalMs / _cpuSampleWallTotalMs) : 0.0;
            double cpuTotalPct = Environment.ProcessorCount > 0 ? (cpuCoresEquiv / Environment.ProcessorCount) * 100.0 : 0.0;
            double profilerOverheadMs = _profilerSelfOverheadTicks * InvFreqMs;
            double profilerOverheadPerTickUs = _totalTicksObserved > 0 ? (profilerOverheadMs * 1000.0 / _totalTicksObserved) : 0.0;

            var tickStats = ComputeStats(
                "ServerTickWallDelta",
                "server_main_thread",
                _tickDeltaRing,
                _tickDeltaCount,
                _totalTicksObserved,
                _tickDeltaSumMs,
                _tickDeltaMaxMs,
                _totalTicksObserved);

            var spikesList = new List<ServerTickSpikeSample>(_spikeCount);
            int spikeStart = _spikeCount < 128 ? 0 : _spikeWriteIdx;
            for (int i = 0; i < _spikeCount; i++)
            {
                spikesList.Add(_spikes[(spikeStart + i) & 127]);
            }

            var tickPayload = new
            {
                schema = "csbot.server_tick_latency_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                bench_mode = BenchMode,
                build_dll_sha256 = BuildDllSha256,
                thread_identity = "server_main_thread",
                nominal_tick_interval_s = Math.Round(_nominalTickIntervalSec, 6),
                nominal_tickrate_hz = Math.Round(NominalTickrateHz, 2),
                tick_budget_ms = Math.Round(_tickBudgetMs, 3),
                observed_wall_session_s = Math.Round(wallSessionSec, 2),
                effective_tickrate_hz = Math.Round(effectiveTickrate, 2),
                total_ticks_measured = _totalTicksObserved,
                active_bots_avg = Math.Round(avgBots, 2),
                tick_wall_delta_ms = new
                {
                    mean = tickStats.MeanMs,
                    p50 = tickStats.P50Ms,
                    p95 = tickStats.P95Ms,
                    p99 = tickStats.P99Ms,
                    max = tickStats.MaxMs,
                    samples = tickStats.SampleCount
                },
                overruns = new
                {
                    ticks_over_budget = _ticksOverBudget,
                    pct_over_budget = _totalTicksObserved > 0 ? Math.Round(_ticksOverBudget * 100.0 / _totalTicksObserved, 3) : 0.0,
                    ticks_over_20ms = _ticksOver20Ms,
                    ticks_over_31_25ms = _ticksOver31_25Ms,
                    accumulated_overrun_ms = Math.Round(_accumulatedOverrunMs, 3)
                },
                process_cpu_vs_wall = new
                {
                    cpu_time_ms = Math.Round(_cpuTimeDeltaTotalMs, 2),
                    wall_time_ms = Math.Round(_cpuSampleWallTotalMs, 2),
                    cpu_cores_equivalent = Math.Round(cpuCoresEquiv, 3),
                    cpu_total_host_pct = Math.Round(cpuTotalPct, 2),
                    logical_processors = Environment.ProcessorCount
                },
                gc_and_memory = new
                {
                    gc_gen0_collections = gc0Delta,
                    gc_gen1_collections = gc1Delta,
                    gc_gen2_collections = gc2Delta,
                    managed_heap_avg_mb = Math.Round(avgManagedMb, 2),
                    managed_heap_peak_mb = Math.Round(peakManagedMb, 2)
                },
                profiler_overhead = new
                {
                    total_self_ms = Math.Round(profilerOverheadMs, 3),
                    avg_self_us_per_tick = Math.Round(profilerOverheadPerTickUs, 3)
                },
                recent_spikes_over_24ms_or_gc2 = spikesList
            };

            var compList = new List<LatencyStatsSummary>(ComponentCount);
            for (int i = 0; i < ComponentCount; i++)
            {
                compList.Add(ComputeStats(
                    ComponentNames[i],
                    "server_main_thread",
                    _compRings[i],
                    _compSampleCount[i],
                    _compCallsTotal[i],
                    _compTotalMs[i],
                    _compMaxMs[i],
                    _totalTicksObserved));
            }

            var compPayload = new
            {
                schema = "csbot.csbot_component_latency_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                bench_mode = BenchMode,
                build_dll_sha256 = BuildDllSha256,
                thread_identity = "server_main_thread",
                total_ticks_measured = _totalTicksObserved,
                active_bots_avg = Math.Round(avgBots, 2),
                tick_budget_ms = Math.Round(_tickBudgetMs, 3),
                components = compList
            };

            var opts = CsBotJsonOptions.Indented;
            File.WriteAllText(tickPath, JsonSerializer.Serialize(tickPayload, opts));
            File.WriteAllText(compPath, JsonSerializer.Serialize(compPayload, opts));
        }

        return (tickPath, compPath);
    }
}
