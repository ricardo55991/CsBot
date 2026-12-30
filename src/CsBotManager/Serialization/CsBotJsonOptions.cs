using System.Text.Json;

namespace CsBotManager.Serialization;

/// <summary>
/// Instâncias compartilhadas e imutáveis de <see cref="JsonSerializerOptions"/>
/// para evitar alocações repetidas de metadata/cache de serialização em dumps e relatórios (PERF-09).
/// </summary>
public static class CsBotJsonOptions
{
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false
    };

    public static readonly JsonSerializerOptions CaseInsensitive = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static readonly JsonSerializerOptions IndentedCaseInsensitive = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
}
