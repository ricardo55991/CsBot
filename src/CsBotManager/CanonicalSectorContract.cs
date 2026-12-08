using System;
using System.Collections.Generic;

namespace CsBotManager;

public enum CanonicalSector
{
    Unknown = 0,
    A = 1,
    B = 2,
    Mid = 3,
    Ct = 4,
    T = 5
}

public sealed record SectorChangeEvaluation(
    bool SectorChanged,
    bool IsDynamicContextUnknown,
    CanonicalSector CurrentCanonical,
    CanonicalSector FrozenCanonical,
    string Reason);

/// <summary>
/// Normalizador único e canônico de setores para todas as fronteiras do Positioning V3.
/// Usa exclusivamente tabela explícita e contrato canônico por spotId (jamais heurísticas de substring como Contains("A")).
/// Aliases ambíguos sem spotId resolvido retornam CanonicalSector.Unknown.
/// </summary>
public static class CanonicalSectorNormalizer
{
    private static readonly Dictionary<string, CanonicalSector> ExplicitAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = CanonicalSector.A,
        ["Bombsite A"] = CanonicalSector.A,
        ["SITE_A"] = CanonicalSector.A,
        ["A_SITE"] = CanonicalSector.A,
        ["Palácio A"] = CanonicalSector.A,
        ["Palacio A"] = CanonicalSector.A,
        ["Rampa A"] = CanonicalSector.A,
        ["Jungle"] = CanonicalSector.A,
        ["Cabecinha"] = CanonicalSector.A,
        ["Duto / Vents"] = CanonicalSector.A,

        ["B"] = CanonicalSector.B,
        ["Bombsite B"] = CanonicalSector.B,
        ["SITE_B"] = CanonicalSector.B,
        ["B_SITE"] = CanonicalSector.B,
        ["Apartamentos B"] = CanonicalSector.B,
        ["Mercado B"] = CanonicalSector.B,

        ["MID"] = CanonicalSector.Mid,
        ["Mid"] = CanonicalSector.Mid,
        ["Middle"] = CanonicalSector.Mid,
        ["Conector"] = CanonicalSector.Mid,
        ["Janela do Meio"] = CanonicalSector.Mid,
        ["Ladder Room"] = CanonicalSector.Mid,
        ["Top Mid"] = CanonicalSector.Mid,
        ["Underground"] = CanonicalSector.Mid,

        ["CT"] = CanonicalSector.Ct,
        ["Base CT"] = CanonicalSector.Ct,
        ["Base CT / Ticket"] = CanonicalSector.Ct,
        ["CT_SPAWN"] = CanonicalSector.Ct,
        ["SPAWN_CT"] = CanonicalSector.Ct,

        ["T"] = CanonicalSector.T,
        ["TR"] = CanonicalSector.T,
        ["T_SPAWN"] = CanonicalSector.T,
        ["TR_SPAWN"] = CanonicalSector.T,
        ["SPAWN_T"] = CanonicalSector.T,
        ["SPAWN_TR"] = CanonicalSector.T,
        ["Base T"] = CanonicalSector.T,
        ["Base TR"] = CanonicalSector.T,
    };

    private static readonly Dictionary<string, CanonicalSector> CanonicalSpotSectorById = BuildSpotMap();

    private static Dictionary<string, CanonicalSector> BuildSpotMap()
    {
        var map = new Dictionary<string, CanonicalSector>(StringComparer.OrdinalIgnoreCase);
        var ids = PositioningSpotSemanticContract.CanonicalSpotIds;
        var secs = PositioningSpotSemanticContract.NeuralSectors;
        int len = Math.Min(ids.Length, secs.Length);
        for (int i = 0; i < len; i++)
        {
            map[ids[i]] = Normalize(secs[i]);
        }
        return map;
    }

    public static CanonicalSector Normalize(string? rawSector)
    {
        if (string.IsNullOrWhiteSpace(rawSector))
            return CanonicalSector.Unknown;

        string trimmed = rawSector.Trim();
        return ExplicitAliases.TryGetValue(trimmed, out var sector)
            ? sector
            : CanonicalSector.Unknown;
    }

    public static CanonicalSector NormalizeSpotSector(string? spotId, string? rawSector = null)
    {
        if (!string.IsNullOrWhiteSpace(spotId)
            && CanonicalSpotSectorById.TryGetValue(spotId.Trim(), out var contractSector)
            && contractSector != CanonicalSector.Unknown)
        {
            return contractSector;
        }
        return Normalize(rawSector);
    }

    public static string ToCanonicalString(CanonicalSector sector) => sector switch
    {
        CanonicalSector.A => "A",
        CanonicalSector.B => "B",
        CanonicalSector.Mid => "MID",
        CanonicalSector.Ct => "CT",
        CanonicalSector.T => "T",
        _ => "UNKNOWN"
    };

    public static int ToSectorHeadIndex(CanonicalSector sector) => sector switch
    {
        CanonicalSector.A => 0,
        CanonicalSector.B => 1,
        CanonicalSector.Mid => 2,
        CanonicalSector.Ct => 3,
        CanonicalSector.T => 4,
        _ => -1
    };

    public static SectorChangeEvaluation EvaluateSectorChange(CanonicalSector current, CanonicalSector frozen)
    {
        if (current == CanonicalSector.Unknown || frozen == CanonicalSector.Unknown)
        {
            return new SectorChangeEvaluation(
                SectorChanged: false,
                IsDynamicContextUnknown: true,
                CurrentCanonical: current,
                FrozenCanonical: frozen,
                Reason: "DYNAMIC_CONTEXT_UNKNOWN");
        }

        bool changed = current != frozen;
        return new SectorChangeEvaluation(
            SectorChanged: changed,
            IsDynamicContextUnknown: false,
            CurrentCanonical: current,
            FrozenCanonical: frozen,
            Reason: changed ? "CANONICAL_SECTOR_CHANGED" : string.Empty);
    }

    public static IReadOnlyDictionary<string, CanonicalSector> GetExplicitAliasesTable() => ExplicitAliases;
}
