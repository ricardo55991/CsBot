using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CsBotManager.Telemetry;

public sealed record MovementWriteAuditSnapshot(
    long LookAtWritesTotal,
    long IsStoppingWritesTotal,
    long ForceEquipRequestsTotal,
    long LookAtOverwriteTransitions,
    long IsStoppingOverwriteTransitions,
    long ForceEquipWithoutAuthorizationHint,
    Dictionary<string, long> LookAtWritesByWriter,
    Dictionary<string, long> IsStoppingWritesByWriter,
    Dictionary<string, long> ForceEquipRequestsByWriter,
    Dictionary<string, long> LookAtOverwritePairs,
    Dictionary<string, long> IsStoppingOverwritePairs);

/// <summary>
/// Hardening não intrusivo: trilha leve de writers para LookAtSpot / IsStopping / ForceEquipBestFirearm.
/// Não aplica bloqueio nem altera autoridade efetiva; apenas instrumenta origem/autorização/sobrescrita.
///
/// Otimização de hot path:
/// - evita strings dinâmicas por tick com catálogos/cache de chaves estáveis;
/// - evita AddOrUpdate por incremento via CounterCell + Interlocked;
/// - preserva integralmente formato e semântica dos campos exportados.
/// </summary>
public static class MovementWriteAudit
{
    private sealed class CounterCell
    {
        public long Value;
    }

    private static long _lookAtWritesTotal;
    private static long _isStoppingWritesTotal;
    private static long _forceEquipRequestsTotal;
    private static long _lookAtOverwriteTransitions;
    private static long _isStoppingOverwriteTransitions;
    private static long _forceEquipWithoutAuthorizationHint;

    private static readonly ConcurrentDictionary<string, CounterCell> _lookAtWritesByWriter = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, CounterCell> _isStoppingWritesByWriter = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, CounterCell> _forceEquipByWriter = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, CounterCell> _lookAtOverwritePairs = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, CounterCell> _isStoppingOverwritePairs = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<int, string> _lastLookAtWriterBySlot = new();
    private static readonly ConcurrentDictionary<int, string> _lastIsStoppingWriterBySlot = new();

    // Catálogos estáveis de chave -> string renderizada (evita concatenação por tick)
    private static readonly ConcurrentDictionary<(string Writer, bool Authorized, string Path), string> _baseKeyCatalog = new();
    private static readonly ConcurrentDictionary<(string Writer, bool Authorized, string Path, bool Value), string> _isStoppingKeyCatalog = new();
    private static readonly ConcurrentDictionary<(string Prev, string Curr), string> _pairKeyCatalog = new();

    private const string UnknownWriter = "UNKNOWN_WRITER";
    private const string UnspecifiedPath = "unspecified";

    private static string NormalizeWriter(string writerId)
    {
        if (string.IsNullOrWhiteSpace(writerId)) return UnknownWriter;
        return writerId.Trim();
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return UnspecifiedPath;
        return path.Trim();
    }

    private static string GetBaseKey(string writerId, bool authorized, string path)
    {
        string w = NormalizeWriter(writerId);
        string p = NormalizePath(path);
        return _baseKeyCatalog.GetOrAdd((w, authorized, p), static t =>
            $"{t.Writer}|auth={(t.Authorized ? 1 : 0)}|path={t.Path}");
    }

    private static string GetIsStoppingKey(string writerId, bool authorized, string path, bool isStoppingValue)
    {
        string w = NormalizeWriter(writerId);
        string p = NormalizePath(path);
        return _isStoppingKeyCatalog.GetOrAdd((w, authorized, p, isStoppingValue), static t =>
            $"{t.Writer}|auth={(t.Authorized ? 1 : 0)}|path={t.Path}|value={(t.Value ? 1 : 0)}");
    }

    private static string GetPairKey(string prev, string curr)
    {
        return _pairKeyCatalog.GetOrAdd((prev, curr), static t => $"{t.Prev}=>{t.Curr}");
    }

    private static void IncrementCounter(ConcurrentDictionary<string, CounterCell> counters, string key)
    {
        var cell = counters.GetOrAdd(key, static _ => new CounterCell());
        Interlocked.Increment(ref cell.Value);
    }

    private static Dictionary<string, long> SnapshotCounters(ConcurrentDictionary<string, CounterCell> counters)
    {
        return counters.ToDictionary(
            kv => kv.Key,
            kv => Interlocked.Read(ref kv.Value.Value),
            StringComparer.Ordinal);
    }

    public static void RecordLookAtWrite(int slot, string writerId, bool authorized, string path)
    {
        string key = GetBaseKey(writerId, authorized, path);
        Interlocked.Increment(ref _lookAtWritesTotal);
        IncrementCounter(_lookAtWritesByWriter, key);

        if (_lastLookAtWriterBySlot.TryGetValue(slot, out string? prev) &&
            !ReferenceEquals(prev, key) &&
            !string.Equals(prev, key, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _lookAtOverwriteTransitions);
            string pairKey = GetPairKey(prev, key);
            IncrementCounter(_lookAtOverwritePairs, pairKey);
        }
        _lastLookAtWriterBySlot[slot] = key;
    }

    public static void RecordIsStoppingWrite(int slot, string writerId, bool isStoppingValue, bool authorized, string path)
    {
        string key = GetIsStoppingKey(writerId, authorized, path, isStoppingValue);
        Interlocked.Increment(ref _isStoppingWritesTotal);
        IncrementCounter(_isStoppingWritesByWriter, key);

        if (_lastIsStoppingWriterBySlot.TryGetValue(slot, out string? prev) &&
            !ReferenceEquals(prev, key) &&
            !string.Equals(prev, key, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _isStoppingOverwriteTransitions);
            string pairKey = GetPairKey(prev, key);
            IncrementCounter(_isStoppingOverwritePairs, pairKey);
        }
        _lastIsStoppingWriterBySlot[slot] = key;
    }

    public static void RecordForceEquipRequest(int slot, string writerId, bool authorizationChecked, string path)
    {
        string key = GetBaseKey(writerId, authorizationChecked, path);
        Interlocked.Increment(ref _forceEquipRequestsTotal);
        IncrementCounter(_forceEquipByWriter, key);
        if (!authorizationChecked)
            Interlocked.Increment(ref _forceEquipWithoutAuthorizationHint);
    }

    public static MovementWriteAuditSnapshot GetSnapshot()
    {
        return new MovementWriteAuditSnapshot(
            Interlocked.Read(ref _lookAtWritesTotal),
            Interlocked.Read(ref _isStoppingWritesTotal),
            Interlocked.Read(ref _forceEquipRequestsTotal),
            Interlocked.Read(ref _lookAtOverwriteTransitions),
            Interlocked.Read(ref _isStoppingOverwriteTransitions),
            Interlocked.Read(ref _forceEquipWithoutAuthorizationHint),
            SnapshotCounters(_lookAtWritesByWriter),
            SnapshotCounters(_isStoppingWritesByWriter),
            SnapshotCounters(_forceEquipByWriter),
            SnapshotCounters(_lookAtOverwritePairs),
            SnapshotCounters(_isStoppingOverwritePairs));
    }

    public static void Reset()
    {
        Interlocked.Exchange(ref _lookAtWritesTotal, 0);
        Interlocked.Exchange(ref _isStoppingWritesTotal, 0);
        Interlocked.Exchange(ref _forceEquipRequestsTotal, 0);
        Interlocked.Exchange(ref _lookAtOverwriteTransitions, 0);
        Interlocked.Exchange(ref _isStoppingOverwriteTransitions, 0);
        Interlocked.Exchange(ref _forceEquipWithoutAuthorizationHint, 0);

        _lookAtWritesByWriter.Clear();
        _isStoppingWritesByWriter.Clear();
        _forceEquipByWriter.Clear();
        _lookAtOverwritePairs.Clear();
        _isStoppingOverwritePairs.Clear();
        _lastLookAtWriterBySlot.Clear();
        _lastIsStoppingWriterBySlot.Clear();

        // Catálogos também são limpos para evitar crescimento sem limite entre partidas.
        _baseKeyCatalog.Clear();
        _isStoppingKeyCatalog.Clear();
        _pairKeyCatalog.Clear();
    }
}
