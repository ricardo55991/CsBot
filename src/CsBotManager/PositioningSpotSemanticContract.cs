using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// MARCO 2B.10.2 — Contrato semântico congelado dos 53 spots de de_mirage.
///
/// Autoridade SEMÂNTICA do modelo (decisão do usuário, 2B.10.2):
///   - índice de classe ONNX -> canonical spot id
///   - canonical spot id      -> setor neural canônico (A | B | MID | CT)
///   - canonical spot id      -> allowed_roles do contrato de treino
///
/// O perfil C# (MapProfiles/de_mirage.json) permanece a autoridade FÍSICA:
///   coordenadas, NavMesh, reachability, rotas certificadas e disponibilidade do spot.
///
/// As tabelas são geradas por tools/phase3a_training/gen_2b102_spot_semantic_contract.py
/// (PositioningSpotSemanticContract.Generated.cs) a partir de:
///   datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json
///   datasets/mirage_v2/contracts/spot_semantic_classification.json
///   tools/phase3a_training/materialize_full_temporal_index.py::get_spot_macro
///
/// NUNCA indexar a lista do perfil por posição sem validar este contrato antes.
/// </summary>
public static partial class PositioningSpotSemanticContract
{
    public const string SectorSource = GeneratedSectorRuleSource;
    public const string UnknownSector = "UNKNOWN";

    // Lazy: a ordem de inicialização de campos estáticos entre arquivos parciais não é garantida.
    private static Dictionary<string, int>? _indexById;
    private static Dictionary<string, int> IndexById => _indexById ??= BuildIndexById();

    private static Dictionary<string, int> BuildIndexById()
    {
        var map = new Dictionary<string, int>(CanonicalSpotIds.Length, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < CanonicalSpotIds.Length; i++)
            map[CanonicalSpotIds[i]] = i;
        return map;
    }

    public static bool TryGetIndex(string? spotId, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(spotId)) return false;
        return IndexById.TryGetValue(spotId.Trim(), out index);
    }

    /// <summary>Índice ONNX -> canonical spot id. Retorna false se o índice estiver fora de [0,53).</summary>
    public static bool TryGetCanonicalId(int classIndex, out string canonicalId)
    {
        if (classIndex >= 0 && classIndex < CanonicalSpotIds.Length)
        {
            canonicalId = CanonicalSpotIds[classIndex];
            return true;
        }
        canonicalId = string.Empty;
        return false;
    }

    /// <summary>Índice ONNX -> setor neural canônico (A|B|MID|CT).</summary>
    public static bool TryGetNeuralSectorByIndex(int classIndex, out string neuralSector)
    {
        if (classIndex >= 0 && classIndex < NeuralSectors.Length)
        {
            neuralSector = NeuralSectors[classIndex];
            return true;
        }
        neuralSector = UnknownSector;
        return false;
    }

    /// <summary>Canonical spot id -> setor neural canônico. Spot fora do contrato => false.</summary>
    public static bool TryGetNeuralSector(string? spotId, out string neuralSector)
    {
        if (TryGetIndex(spotId, out int idx))
        {
            neuralSector = NeuralSectors[idx];
            return true;
        }
        neuralSector = UnknownSector;
        return false;
    }

    /// <summary>Canonical spot id -> allowed_roles (rótulos do contrato de treino, MAIÚSCULOS).</summary>
    public static bool TryGetAllowedRoles(string? spotId, out string[] allowedRoles)
    {
        if (TryGetIndex(spotId, out int idx) && idx < AllowedRolesByIndex.Length)
        {
            allowedRoles = AllowedRolesByIndex[idx];
            return true;
        }
        allowedRoles = Array.Empty<string>();
        return false;
    }

    /// <summary>
    /// Converte o enum de runtime (BotRole) para o rótulo do contrato de treino.
    /// AWPer -> AWPER | EntryFragger -> ENTRY | Rotator -> ROTATOR | Anchor -> ANCHOR
    /// </summary>
    public static string MapRuntimeRole(BotRole role) => role switch
    {
        BotRole.AWPer => "AWPER",
        BotRole.EntryFragger => "ENTRY",
        BotRole.Rotator => "ROTATOR",
        BotRole.Anchor => "ANCHOR",
        _ => "UNKNOWN",
    };

    public static string MapRuntimeRoleString(string? runtimeRole)
    {
        string r = (runtimeRole ?? string.Empty).Trim().ToUpperInvariant();
        return r switch
        {
            "AWPER" or "AWP" => "AWPER",
            "ENTRY" or "ENTRYFRAGGER" => "ENTRY",
            "ROTATOR" or "ROTATE" => "ROTATOR",
            "ANCHOR" => "ANCHOR",
            "SUPPORT" => "SUPPORT",
            "LURK" or "LURKER" => "LURKER",
            "BOMB_CARRIER" or "BOMBCARRIER" => "BOMB_CARRIER",
            _ => "UNKNOWN",
        };
    }

    /// <summary>
    /// Avalia roleCompatible de verdade. Spot fora do contrato ou papel desconhecido => contexto desconhecido.
    /// </summary>
    public static bool TryEvaluateRoleCompatibility(string? spotId, string? runtimeRole, out bool roleCompatible)
    {
        roleCompatible = false;
        if (!TryGetAllowedRoles(spotId, out var roles) || roles.Length == 0) return false;
        string mapped = MapRuntimeRoleString(runtimeRole);
        if (mapped == "UNKNOWN") return false;
        roleCompatible = roles.Contains(mapped, StringComparer.OrdinalIgnoreCase);
        return true;
    }

    /// <summary>
    /// Coerência setor↔spot. Exige neuralSector == setor canônico do spot.
    /// Spot fora do contrato => incoerente (não entra em janela).
    /// </summary>
    public static bool IsSectorSpotCompatible(string? neuralSector, string? spotId, out string canonicalSector)
    {
        bool known = TryGetNeuralSector(spotId, out canonicalSector);
        if (!known) return false;
        return string.Equals((neuralSector ?? string.Empty).Trim(), canonicalSector, StringComparison.OrdinalIgnoreCase);
    }

    public sealed record ContractValidation(
        string Status,
        int ClassCount,
        int ProfileSpotCount,
        int MatchedIds,
        int MismatchedPositions,
        int DuplicateIds,
        int MissingIds,
        string[] Mismatches,
        string ContractVersion,
        string SectorSource);

    public const string StatusOk = "SPOT_INDEX_CONTRACT_OK";
    public const string StatusFailed = "POSITIONING_SPOT_INDEX_CONTRACT_FAILED";

    /// <summary>
    /// §6 — valida em runtime que a ordem de profileSpots é idêntica à ordem das 53 classes.
    /// Nunca indexar a lista do perfil por posição sem esta validação.
    /// </summary>
    public static ContractValidation ValidateProfileOrder(IReadOnlyList<string>? profileSpotIds)
    {
        var mismatches = new List<string>();
        int profileCount = profileSpotIds?.Count ?? 0;
        int matched = 0;
        int mismatched = 0;

        for (int i = 0; i < CanonicalSpotIds.Length; i++)
        {
            string expected = CanonicalSpotIds[i];
            string actual = (profileSpotIds != null && i < profileSpotIds.Count) ? profileSpotIds[i] : string.Empty;
            if (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                matched++;
            }
            else
            {
                mismatched++;
                if (mismatches.Count < 60)
                    mismatches.Add($"index={i} expected='{expected}' profile='{actual}'");
            }
        }
        if (profileCount > CanonicalSpotIds.Length)
        {
            mismatched += profileCount - CanonicalSpotIds.Length;
            if (mismatches.Count < 60)
                mismatches.Add($"profile has {profileCount} spots, contract has {CanonicalSpotIds.Length}");
        }

        int duplicates = (profileSpotIds ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
            .Count(g => g.Count() > 1);

        var missing = CanonicalSpotIds
            .Where(id => profileSpotIds == null || !profileSpotIds.Any(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        bool ok = mismatched == 0 && duplicates == 0 && missing.Length == 0 && profileCount == CanonicalSpotIds.Length;

        return new ContractValidation(
            ok ? StatusOk : StatusFailed,
            CanonicalSpotIds.Length,
            profileCount,
            matched,
            mismatched,
            duplicates,
            missing.Length,
            mismatches.ToArray(),
            GeneratedContractVersion,
            GeneratedSectorRuleSource);
    }

    /// <summary>Materializa a tabela índice ONNX -> canonical id usada na auditoria.</summary>
    public static (int Index, string CanonicalId, string NeuralSector, string[] AllowedRoles)[] ExportTable()
    {
        var rows = new (int, string, string, string[])[CanonicalSpotIds.Length];
        for (int i = 0; i < CanonicalSpotIds.Length; i++)
            rows[i] = (i, CanonicalSpotIds[i], NeuralSectors[i], AllowedRolesByIndex[i]);
        return rows;
    }
}
