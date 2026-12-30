using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsBotManager;

/// <summary>
/// Escritor JSONL assincrono por sessao (Onda 4.3, endurecido apos revisao independente):
/// - Fila lock-free com sincronizacao de ciclo de vida via lock (sem race EnqueueLine vs Dispose);
/// - Sempre UTF-8 sem BOM;
/// - Criacao de diretorio fora da thread principal (zero I/O sincrono no OnTick);
/// - Flush via barreira TaskCompletionSource (so retorna apos WriteLineAsync + FlushAsync reais).
/// </summary>
public sealed class SessionJsonlAsyncWriter : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lifecycleGate = new();
    private readonly ConcurrentQueue<(string? Line, TaskCompletionSource<bool>? Barrier)> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private readonly bool _append;
    private bool _disposed;
    private long _writtenCount;
    private int _writeErrors;

    public string OutputPath { get; }
    public long WrittenCount => Interlocked.Read(ref _writtenCount);
    public int WriteErrors => Volatile.Read(ref _writeErrors);

    public SessionJsonlAsyncWriter(string outputPath, bool append = false)
    {
        OutputPath = outputPath ?? throw new ArgumentNullException(nameof(outputPath));
        _append = append;
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void EnqueueLine(string jsonLine)
    {
        if (string.IsNullOrEmpty(jsonLine)) return;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _queue.Enqueue((jsonLine, null));
            try { _signal.Set(); } catch { }
        }
    }

    public void Flush(TimeSpan timeout)
    {
        TaskCompletionSource<bool> tcs;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue((null, tcs));
            try { _signal.Set(); } catch { }
        }
        try { tcs.Task.Wait(timeout); } catch { }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            string? dir = Path.GetDirectoryName(OutputPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            await using var writer = new StreamWriter(OutputPath, append: _append, Utf8NoBom) { AutoFlush = false };
            while (true)
            {
                int n = 0;
                while (_queue.TryDequeue(out var item))
                {
                    if (item.Line != null)
                    {
                        await writer.WriteLineAsync(item.Line);
                        Interlocked.Increment(ref _writtenCount);
                        n++;
                    }
                    if (item.Barrier != null)
                    {
                        if (n > 0)
                        {
                            await writer.FlushAsync();
                            n = 0;
                        }
                        item.Barrier.TrySetResult(true);
                    }
                }
                if (n > 0) await writer.FlushAsync();
                if (_cts.IsCancellationRequested && _queue.IsEmpty) break;
                _signal.WaitOne(100);
            }
            await writer.FlushAsync();
        }
        catch
        {
            Interlocked.Increment(ref _writeErrors);
            while (_queue.TryDequeue(out var rem))
            {
                rem.Barrier?.TrySetResult(false);
            }
        }
    }

    public void Dispose()
    {
        bool finished = false;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            try { _signal.Set(); } catch { }
        }
        try { finished = _writerTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
        if (finished)
        {
            try { _signal.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
        }
    }
}
