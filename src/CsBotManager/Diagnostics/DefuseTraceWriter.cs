using System.Collections.Concurrent;

namespace CsBotManager.Diagnostics;

/// <summary>
/// Gravador assíncrono e thread-safe para telemetria JSONL de defuse (ARQ-02).
/// Instanciável para testes isolados, preservando <see cref="Default"/> para runtime.
/// </summary>
public sealed class DefuseTraceWriter
{
    public const string DefaultTracePath = @"E:\CS2_AI_Server\debug_logs\defuse_trace.jsonl";
    public const string DefaultScenarioFlagPath = @"E:\CS2_AI_Server\debug_logs\utility_scenarios_request.flag";

    public static readonly DefuseTraceWriter Default = new(DefaultTracePath, DefaultScenarioFlagPath);

    private readonly object _fileLock = new();
    private readonly ConcurrentQueue<string> _queue = new();
    private int _drainRunning;
    private long _checkTickMs;
    private bool _cachedEnabled;

    public string TracePath { get; }
    public string ScenarioFlagPath { get; }

    public DefuseTraceWriter(string tracePath, string scenarioFlagPath)
    {
        TracePath = tracePath;
        ScenarioFlagPath = scenarioFlagPath;
    }

    public bool IsEnabled()
    {
        long nowMs = Environment.TickCount64;
        if (nowMs - Interlocked.Read(ref _checkTickMs) < 1000)
        {
            return _cachedEnabled;
        }
        bool enabled = false;
        try
        {
            string? env = Environment.GetEnvironmentVariable("CSBOT_DEFUSE_TRACE");
            if (string.Equals(env, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(env, "true", StringComparison.OrdinalIgnoreCase))
            {
                enabled = true;
            }
            else if (!string.IsNullOrWhiteSpace(ScenarioFlagPath) && File.Exists(ScenarioFlagPath))
            {
                enabled = true;
            }
        }
        catch { }
        _cachedEnabled = enabled;
        Interlocked.Exchange(ref _checkTickMs, nowMs);
        return enabled;
    }

    public void InvalidateCache() => Interlocked.Exchange(ref _checkTickMs, 0);

    public void EnqueueLine(string line)
    {
        _queue.Enqueue(line);
        if (Interlocked.CompareExchange(ref _drainRunning, 1, 0) == 0)
        {
            _ = Task.Run(DrainLoop);
        }
    }

    public void FlushSync()
    {
        var batch = new System.Text.StringBuilder();
        while (_queue.TryDequeue(out string? l))
        {
            batch.AppendLine(l);
        }
        if (batch.Length > 0)
        {
            var dir = Path.GetDirectoryName(TracePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            lock (_fileLock)
            {
                File.AppendAllText(TracePath, batch.ToString());
            }
        }
    }

    private void DrainLoop()
    {
        try
        {
            var dir = Path.GetDirectoryName(TracePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            while (true)
            {
                var batch = new System.Text.StringBuilder();
                while (_queue.TryDequeue(out string? l))
                {
                    batch.AppendLine(l);
                }
                if (batch.Length > 0)
                {
                    lock (_fileLock)
                    {
                        File.AppendAllText(TracePath, batch.ToString());
                    }
                }
                if (_queue.IsEmpty) break;
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _drainRunning, 0);
            if (!_queue.IsEmpty && Interlocked.CompareExchange(ref _drainRunning, 1, 0) == 0)
            {
                try
                {
                    var sb2 = new System.Text.StringBuilder();
                    while (_queue.TryDequeue(out string? l2)) sb2.AppendLine(l2);
                    if (sb2.Length > 0)
                    {
                        lock (_fileLock) { File.AppendAllText(TracePath, sb2.ToString()); }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _drainRunning, 0); }
            }
        }
    }
}
