using System.Globalization;
using System.Text;
using CsBotManager.Domain;

namespace CsBotManager.Tactics;

/// <summary>
/// Resolve nomes de setor, áreas-alvo, aliases e chokepoints para um ResolvedSite canônico
/// usando igualdade exata normalizada (sem acentos/trim/lowercase), eliminando bugs como
/// "Bombsite A".Contains("B") ou "banga A".Contains("b"). (Item 10)
/// </summary>
public static class MapSiteResolver
{
    private static readonly Dictionary<string, ResolvedSite> ExactAliases = new(StringComparer.Ordinal)
    {
        // Bombsite A
        ["a"] = ResolvedSite.A,
        ["bomb a"] = ResolvedSite.A,
        ["bombsite a"] = ResolvedSite.A,
        ["site a"] = ResolvedSite.A,
        ["rampa"] = ResolvedSite.A,
        ["rampa a"] = ResolvedSite.A,
        ["ramp a"] = ResolvedSite.A,
        ["a ramp"] = ResolvedSite.A,
        ["caverna"] = ResolvedSite.A,
        ["palacio"] = ResolvedSite.A,
        ["palace"] = ResolvedSite.A,
        ["a palace"] = ResolvedSite.A,
        ["cabecinha"] = ResolvedSite.A,
        ["escada a"] = ResolvedSite.A,
        ["stairs"] = ResolvedSite.A,
        ["a stairs"] = ResolvedSite.A,
        ["ticket"] = ResolvedSite.A,
        ["ticket / ct"] = ResolvedSite.A,
        ["base ct / ticket"] = ResolvedSite.A,
        ["jungle"] = ResolvedSite.A,
        ["firebox"] = ResolvedSite.A,
        ["ninja"] = ResolvedSite.A,
        ["triple"] = ResolvedSite.A,
        ["tetris"] = ResolvedSite.A,
        ["sanduiche"] = ResolvedSite.A,
        ["sandwich"] = ResolvedSite.A,
        ["ct a"] = ResolvedSite.A,

        // Bombsite B
        ["b"] = ResolvedSite.B,
        ["bomb b"] = ResolvedSite.B,
        ["bombsite b"] = ResolvedSite.B,
        ["site b"] = ResolvedSite.B,
        ["tapete"] = ResolvedSite.B,
        ["tapete b"] = ResolvedSite.B,
        ["apartamentos"] = ResolvedSite.B,
        ["apartamentos b"] = ResolvedSite.B,
        ["apartments b"] = ResolvedSite.B,
        ["b apartments"] = ResolvedSite.B,
        ["apps"] = ResolvedSite.B,
        ["apps b"] = ResolvedSite.B,
        ["b apps"] = ResolvedSite.B,
        ["van"] = ResolvedSite.B,
        ["b van"] = ResolvedSite.B,
        ["banco"] = ResolvedSite.B,
        ["bench"] = ResolvedSite.B,
        ["b bench"] = ResolvedSite.B,
        ["mercado"] = ResolvedSite.B,
        ["mercado b"] = ResolvedSite.B,
        ["market"] = ResolvedSite.B,
        ["market b"] = ResolvedSite.B,
        ["b market"] = ResolvedSite.B,
        ["cozinha"] = ResolvedSite.B,
        ["cozinha b"] = ResolvedSite.B,
        ["kitchen"] = ResolvedSite.B,
        ["kitchen b"] = ResolvedSite.B,
        ["b kitchen"] = ResolvedSite.B,
        ["short b"] = ResolvedSite.B,
        ["b short"] = ResolvedSite.B,
        ["l"] = ResolvedSite.B,
        ["arco"] = ResolvedSite.B,

        // Mid / Meio
        ["mid"] = ResolvedSite.Mid,
        ["meio"] = ResolvedSite.Mid,
        ["top mid"] = ResolvedSite.Mid,
        ["janela"] = ResolvedSite.Mid,
        ["janela do meio"] = ResolvedSite.Mid,
        ["window"] = ResolvedSite.Mid,
        ["conector"] = ResolvedSite.Mid,
        ["connector"] = ResolvedSite.Mid,
        ["varanda"] = ResolvedSite.Mid,
        ["catwalk"] = ResolvedSite.Mid,
        ["varanda / catwalk"] = ResolvedSite.Mid,
        ["short"] = ResolvedSite.Mid,
        ["underpass"] = ResolvedSite.Mid,
        ["beco"] = ResolvedSite.Mid,
        ["rato"] = ResolvedSite.Mid,
        ["saida do rato"] = ResolvedSite.Mid,
        ["beco / saida do rato"] = ResolvedSite.Mid,
        ["cadeira"] = ResolvedSite.Mid,
        ["chair"] = ResolvedSite.Mid,
    };

    public static string NormalizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string decomposed = raw.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool prevSpace = false;
        foreach (char c in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            char lc = char.ToLowerInvariant(c);
            if (char.IsWhiteSpace(lc) || lc == '_' || lc == '-')
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(lc);
                prevSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    public static SiteResolutionResult Resolve(string? input, MapProfileManager? profile = null)
    {
        string norm = NormalizeToken(input);
        if (string.IsNullOrEmpty(norm))
            return SiteResolutionResult.UnknownResult;

        if (ExactAliases.TryGetValue(norm, out var exact))
        {
            return new SiteResolutionResult(exact, norm, "ExactAlias", false);
        }

        if (profile != null)
        {
            foreach (var cp in profile.GetChokepoints())
            {
                if (NormalizeToken(cp.Id) == norm ||
                    NormalizeToken(cp.Name) == norm ||
                    NormalizeToken(cp.Sector) == norm ||
                    cp.Synonyms.Any(s => NormalizeToken(s) == norm))
                {
                    var cpSite = ResolveSiteCodeOnly(cp.AssociatedBomb);
                    return new SiteResolutionResult(cpSite, cp.Id, "MapChokepoint", false);
                }
            }
        }

        // Checa também partes separadas por '/' (ex: "Rampa A / Caverna")
        if (input != null && input.Contains('/'))
        {
            var resolvedParts = new HashSet<ResolvedSite>();
            foreach (string part in input.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pRes = Resolve(part, profile);
                if (pRes.Site != ResolvedSite.Unknown)
                    resolvedParts.Add(pRes.Site);
            }
            if (resolvedParts.Count == 1)
            {
                return new SiteResolutionResult(resolvedParts.First(), norm, "SlashComposite", false);
            }
            if (resolvedParts.Count > 1)
            {
                return new SiteResolutionResult(ResolvedSite.Unknown, norm, "SlashCompositeAmbiguous", true);
            }
        }

        return new SiteResolutionResult(ResolvedSite.Unknown, norm, "Unresolved", false);
    }

    public static ResolvedSite ResolveSiteCodeOnly(string? siteCode)
    {
        string norm = NormalizeToken(siteCode);
        return norm switch
        {
            "a" or "bombsite a" or "bomb a" or "site a" => ResolvedSite.A,
            "b" or "bombsite b" or "bomb b" or "site b" => ResolvedSite.B,
            "mid" or "meio" => ResolvedSite.Mid,
            _ => ResolvedSite.Unknown
        };
    }

    public static ResolvedSite ResolveFromTacticIdOrOrder(string? tacticId, string? explicitTargetSite, string? targetArea, MapProfileManager? profile = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitTargetSite))
        {
            var explicitRes = ResolveSiteCodeOnly(explicitTargetSite);
            if (explicitRes != ResolvedSite.Unknown) return explicitRes;
        }
        if (!string.IsNullOrWhiteSpace(targetArea))
        {
            var areaRes = Resolve(targetArea, profile);
            if (areaRes.Site != ResolvedSite.Unknown) return areaRes.Site;
        }
        if (!string.IsNullOrWhiteSpace(tacticId))
        {
            var tokens = NormalizeToken(tacticId).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool hasA = tokens.Contains("a");
            bool hasB = tokens.Contains("b");
            if (hasA && !hasB) return ResolvedSite.A;
            if (hasB && !hasA) return ResolvedSite.B;
        }
        return ResolvedSite.Unknown;
    }
}
