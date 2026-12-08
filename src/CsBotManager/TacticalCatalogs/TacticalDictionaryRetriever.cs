using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager;

public sealed class TacticalDictionaryRoot
{
    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("language")] public string Language { get; set; } = "pt-BR";
    [JsonPropertyName("global_context")] public TacticalGlobalContext GlobalContext { get; set; } = new();
    [JsonPropertyName("maps")] public Dictionary<string, TacticalMapContext> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TacticalGlobalContext
{
    [JsonPropertyName("slang_glossary")] public Dictionary<string, string> SlangGlossary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("tempo_terms")] public Dictionary<string, List<string>> TempoTerms { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TacticalMapContext
{
    [JsonPropertyName("friendly_name")] public string FriendlyName { get; set; } = string.Empty;
    [JsonPropertyName("area_glossary")] public Dictionary<string, string> AreaGlossary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("tactics")] public Dictionary<string, List<TacticalDictionaryEntry>> Tactics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TacticalDictionaryEntry
{
    [JsonPropertyName("tactic_id")] public string TacticId { get; set; } = string.Empty;
    [JsonPropertyName("target_site")] public string TargetSite { get; set; } = "MID";
    [JsonPropertyName("short_description")] public string ShortDescription { get; set; } = string.Empty;
    [JsonPropertyName("lexical_triggers")] public List<string> LexicalTriggers { get; set; } = new();
    [JsonPropertyName("semantic_keywords")] public List<string> SemanticKeywords { get; set; } = new();
    [JsonPropertyName("anti_confusion_note")] public string AntiConfusionNote { get; set; } = string.Empty;
    [JsonPropertyName("example_calls")] public List<string> ExampleCalls { get; set; } = new();
}

public sealed record RankedTacticCandidate(TacticalDictionaryEntry Entry, double CosineScore);

/// <summary>
/// Recuperador vetorial TF-IDF in-memory (word + bigram + char 3-gram) separado por contexto global e por mapa.
/// Opera em menos de 0.5ms sem dependências externas e gera contexto semântico compacto para a Camada 2 (lfm3:1.7b / qwen3:1.7b).
/// </summary>
public sealed class TacticalDictionaryRetriever
{
    public const string FixedClassifierSystemPrompt =
        "Você é um classificador tático de Counter-Strike 2 em PT-BR. " +
        "Analise a call do jogador, o glossário do mapa ativo e as táticas candidatas ordenadas por relevância. " +
        "Escolha EXATAMENTE 1 tactic_id da lista fornecida. " +
        "Responda APENAS um objeto JSON válido no formato {\"tactic_id\":\"ID_EXATO\",\"target_site\":\"A|B|MID\"}.";

    private readonly TacticalDictionaryRoot _root;
    private readonly Dictionary<string, Dictionary<string, double>> _idfByMapTeam = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(TacticalDictionaryEntry Entry, Dictionary<string, double> Vector)>> _vectorsByMapTeam = new(StringComparer.OrdinalIgnoreCase);

    public TacticalDictionaryRoot Dictionary => _root;
    public bool IsLoaded => _root.Maps.Count > 0;

    public TacticalDictionaryRetriever(string? jsonPath = null)
    {
        _root = LoadFromDisk(jsonPath) ?? new TacticalDictionaryRoot();
        BuildVectorIndex();
    }

    public static string NormalizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string decomposed = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            sb.Append(char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) ? c : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public IReadOnlyList<RankedTacticCandidate> RankCandidates(string mapName, CsTeam team, string humanCommandText)
    {
        string key = BuildIndexKey(mapName, team);
        if (!_vectorsByMapTeam.TryGetValue(key, out var entries) || !_idfByMapTeam.TryGetValue(key, out var idf))
            return Array.Empty<RankedTacticCandidate>();

        string normQuery = NormalizeText(humanCommandText);
        // Expande query com traduções de gírias globais e áreas do mapa ativo detectadas
        var expandedTerms = new StringBuilder(normQuery);
        foreach (var kvp in ResolveMatchedGlossary(mapName, normQuery))
        {
            expandedTerms.Append(' ').Append(NormalizeText(kvp.Value));
        }

        var queryVec = ComputeTfIdfVector(ExtractFeatures(expandedTerms.ToString()), idf);
        return entries
            .Select(e => new RankedTacticCandidate(e.Entry, CosineSimilarity(queryVec, e.Vector)))
            .OrderByDescending(r => r.CosineScore)
            .ToList();
    }

    public Dictionary<string, string> ResolveMatchedGlossary(string mapName, string normalizedCommand)
    {
        var matched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(normalizedCommand)) return matched;

        foreach (var kvp in _root.GlobalContext.SlangGlossary)
        {
            string normTerm = NormalizeText(kvp.Key);
            if (!string.IsNullOrEmpty(normTerm) && normalizedCommand.Contains(normTerm, StringComparison.Ordinal))
                matched[kvp.Key] = kvp.Value;
        }

        if (_root.Maps.TryGetValue(mapName, out var mapCtx))
        {
            foreach (var kvp in mapCtx.AreaGlossary)
            {
                string normArea = NormalizeText(kvp.Key);
                if (!string.IsNullOrEmpty(normArea) && normalizedCommand.Contains(normArea, StringComparison.Ordinal))
                    matched[kvp.Key] = kvp.Value;
            }
        }

        return matched;
    }

    public string BuildGuidedPrompt(string mapName, CsTeam team, string humanCommandText, IEnumerable<string> fallbackValidIds)
    {
        string teamTag = team == CsTeam.CounterTerrorist ? "CT" : "TR";
        string normCmd = NormalizeText(humanCommandText);
        var ranked = RankCandidates(mapName, team, humanCommandText);

        if (ranked.Count == 0)
        {
            string validIds = string.Join(", ", fallbackValidIds);
            return $"Mapa: {mapName} | Lado: {teamTag} | Call: \"{humanCommandText}\"\n" +
                   $"Escolha 1 tactic_id de: [{validIds}].\n" +
                   "JSON:";
        }

        var sb = new StringBuilder();
        string friendlyMap = _root.Maps.TryGetValue(mapName, out var mc) && !string.IsNullOrWhiteSpace(mc.FriendlyName)
            ? $"{mc.FriendlyName} ({mapName})"
            : mapName;
        sb.AppendLine($"Mapa ativo: {friendlyMap} | Lado: {teamTag}");
        sb.AppendLine($"Call do jogador: \"{humanCommandText}\"");

        var glossary = ResolveMatchedGlossary(mapName, normCmd);
        if (glossary.Count > 0)
        {
            sb.Append("Glossário detectado: ");
            sb.AppendLine(string.Join("; ", glossary.Select(kv => $"{kv.Key}={kv.Value}")));
        }

        sb.AppendLine("Táticas válidas (ordenadas por relevância):");
        for (int i = 0; i < ranked.Count; i++)
        {
            var c = ranked[i].Entry;
            sb.Append($"{i + 1}. {c.TacticId} (site={c.TargetSite}): {c.ShortDescription}");
            if (!string.IsNullOrWhiteSpace(c.AntiConfusionNote) && i < 3)
                sb.Append($" [{c.AntiConfusionNote}]");
            sb.AppendLine();
        }

        sb.Append("Responda APENAS JSON: {\"tactic_id\":\"ID\",\"target_site\":\"A|B|MID\"}");
        return sb.ToString();
    }

    private void BuildVectorIndex()
    {
        foreach (var mapPair in _root.Maps)
        {
            string mapName = mapPair.Key;
            foreach (var teamPair in mapPair.Value.Tactics)
            {
                string key = $"{mapName}:{teamPair.Key}".ToLowerInvariant();
                var docs = new List<(TacticalDictionaryEntry Entry, Dictionary<string, int> Features)>();
                var df = new Dictionary<string, int>(StringComparer.Ordinal);

                foreach (var entry in teamPair.Value)
                {
                    var textBuilder = new StringBuilder();
                    textBuilder.Append(entry.TacticId.Replace('_', ' ')).Append(' ');
                    textBuilder.Append(entry.ShortDescription).Append(' ');
                    textBuilder.Append(entry.AntiConfusionNote).Append(' ');
                    foreach (var t in entry.LexicalTriggers) textBuilder.Append(t).Append(' ').Append(t).Append(' ');
                    foreach (var k in entry.SemanticKeywords) textBuilder.Append(k).Append(' ').Append(k).Append(' ');
                    foreach (var ex in entry.ExampleCalls) textBuilder.Append(ex).Append(' ');

                    var feats = ExtractFeatures(NormalizeText(textBuilder.ToString()));
                    docs.Add((entry, feats));
                    foreach (string f in feats.Keys)
                    {
                        df[f] = df.TryGetValue(f, out int cur) ? cur + 1 : 1;
                    }
                }

                int totalDocs = Math.Max(1, docs.Count);
                var idf = new Dictionary<string, double>(df.Count, StringComparer.Ordinal);
                foreach (var kvp in df)
                {
                    idf[kvp.Key] = Math.Log((totalDocs + 1.0) / (kvp.Value + 1.0)) + 1.0;
                }

                var vectors = docs.Select(d => (d.Entry, ComputeTfIdfVector(d.Features, idf))).ToList();
                _idfByMapTeam[key] = idf;
                _vectorsByMapTeam[key] = vectors;
            }
        }
    }

    private static Dictionary<string, int> ExtractFeatures(string normalizedText)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(normalizedText)) return counts;

        string[] words = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            AddFeat(counts, "w:" + w, 2);
            if (i + 1 < words.Length)
                AddFeat(counts, "b:" + w + "_" + words[i + 1], 3);
            if (w.Length >= 4)
            {
                for (int c = 0; c <= w.Length - 3; c++)
                    AddFeat(counts, "c:" + w.Substring(c, 3), 1);
            }
        }
        return counts;
    }

    private static void AddFeat(Dictionary<string, int> dict, string key, int weight)
    {
        dict[key] = dict.TryGetValue(key, out int cur) ? cur + weight : weight;
    }

    private static Dictionary<string, double> ComputeTfIdfVector(Dictionary<string, int> features, Dictionary<string, double> idf)
    {
        var vec = new Dictionary<string, double>(features.Count, StringComparer.Ordinal);
        double normSq = 0.0;
        foreach (var kvp in features)
        {
            if (!idf.TryGetValue(kvp.Key, out double weight)) continue;
            double val = (1.0 + Math.Log(kvp.Value)) * weight;
            vec[kvp.Key] = val;
            normSq += val * val;
        }
        if (normSq > 0.0)
        {
            double invNorm = 1.0 / Math.Sqrt(normSq);
            foreach (string k in vec.Keys.ToList())
                vec[k] *= invNorm;
        }
        return vec;
    }

    private static double CosineSimilarity(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0.0;
        var smaller = a.Count <= b.Count ? a : b;
        var larger = a.Count <= b.Count ? b : a;
        double dot = 0.0;
        foreach (var kvp in smaller)
        {
            if (larger.TryGetValue(kvp.Key, out double bv))
                dot += kvp.Value * bv;
        }
        return dot;
    }

    private static string BuildIndexKey(string mapName, CsTeam team)
    {
        string side = team == CsTeam.CounterTerrorist ? "CT" : "TR";
        return $"{mapName}:{side}".ToLowerInvariant();
    }

    private static TacticalDictionaryRoot? LoadFromDisk(string? explicitPath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(explicitPath);
        string baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "TacticalCatalogs", "cs2_tactical_dictionary.json"));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "src", "CsBotManager", "TacticalCatalogs", "cs2_tactical_dictionary.json"));
        candidates.Add(Path.Combine(baseDir, "..", "..", "..", "..", "src", "CsBotManager", "TacticalCatalogs", "cs2_tactical_dictionary.json"));

        foreach (string path in candidates)
        {
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    return JsonSerializer.Deserialize<TacticalDictionaryRoot>(json);
                }
            }
            catch { }
        }
        return null;
    }
}
