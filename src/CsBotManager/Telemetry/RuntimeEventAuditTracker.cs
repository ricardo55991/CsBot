using System.Collections.Concurrent;
using System.Text.Json;
using CsBotManager.Serialization;

namespace CsBotManager.Telemetry;

public sealed class RuntimeEventStats
{
    public string EventName { get; init; } = string.Empty;
    public long TriggerCount { get; set; }
    public ConcurrentDictionary<string, long> NonNullFieldCounts { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, long> NullFieldCounts { get; } = new(StringComparer.Ordinal);
    public string? LastSampleSummary { get; set; }
}

/// <summary>
/// Audita em runtime real quais eventos da CounterStrikeSharp.API e campos efetivamente
/// disparam e vêm preenchidos (Userid, Entityid, Weapon, Coordenadas, Defindex, Site, etc.).
/// </summary>
public sealed class RuntimeEventAuditTracker
{
    private readonly ConcurrentDictionary<string, RuntimeEventStats> _stats = new(StringComparer.Ordinal);
    private readonly object _flushLock = new();
    private string? _lastOutputPath;

    public void Record(string eventName, params (string FieldName, bool IsPresent, string? SampleValue)[] fields)
    {
        var entry = _stats.GetOrAdd(eventName, n => new RuntimeEventStats { EventName = n });
        entry.TriggerCount++;

        var sampleParts = new List<string>(fields.Length);
        foreach (var (fieldName, isPresent, sampleValue) in fields)
        {
            if (isPresent)
            {
                entry.NonNullFieldCounts.AddOrUpdate(fieldName, 1, (_, cur) => cur + 1);
                if (!string.IsNullOrEmpty(sampleValue))
                {
                    sampleParts.Add($"{fieldName}={sampleValue}");
                }
            }
            else
            {
                entry.NullFieldCounts.AddOrUpdate(fieldName, 1, (_, cur) => cur + 1);
                sampleParts.Add($"{fieldName}=NULL");
            }
        }

        if (sampleParts.Count > 0)
        {
            entry.LastSampleSummary = string.Join(", ", sampleParts);
        }
    }

    public IReadOnlyDictionary<string, RuntimeEventStats> GetSnapshot() => _stats;

    public void Reset() => _stats.Clear();

    public string ExportJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        lock (_flushLock)
        {
            Directory.CreateDirectory(outputDir);
            string path = _lastOutputPath ?? Path.Combine(outputDir, $"runtime_events_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            _lastOutputPath = path;

            var payload = new
            {
                schema = "csbot.runtime_events_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                events = _stats.OrderBy(kvp => kvp.Key, StringComparer.Ordinal).ToDictionary(
                    kvp => kvp.Key,
                    kvp => new
                    {
                        trigger_count = kvp.Value.TriggerCount,
                        non_null_fields = kvp.Value.NonNullFieldCounts.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value),
                        null_fields = kvp.Value.NullFieldCounts.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value),
                        last_sample = kvp.Value.LastSampleSummary
                    })
            };

            string json = JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented);
            File.WriteAllText(path, json);
            return path;
        }
    }
}
