using System;
using System.Collections.Generic;

namespace CsBotManager;

/// <summary>
/// MARCO 2B.10.4 §3/§4 — entrada do decoder conjunto setor+spot.
/// Todas as probabilidades são PÓS-MÁSCARA (softmax restrito às classes elegíveis).
/// </summary>
public sealed class JointDecoderInput
{
    /// <summary>Probabilidades pós-máscara das 5 classes de setor (A,B,MID,CT,T).</summary>
    public float[] SectorProbabilities { get; init; } = Array.Empty<float>();

    /// <summary>Probabilidades pós-máscara das 53 classes de spot.</summary>
    public float[] SpotProbabilities { get; init; } = Array.Empty<float>();

    /// <summary>Setor canônico de cada spot do contrato congelado (índice → A|B|MID|CT).</summary>
    public string[] SpotCanonicalSectors { get; init; } = Array.Empty<string>();

    /// <summary>Spot elegível após a máscara aplicada pelo runtime (candidato ∪ supervisionado).</summary>
    public bool[] SpotEligible { get; init; } = Array.Empty<bool>();

    /// <summary>Alcançabilidade física por spot (null = não avaliada ⇒ não bloqueia).</summary>
    public bool[]? SpotReachable { get; init; }

    /// <summary>Rota certificada por spot (null = não avaliada ⇒ não bloqueia).</summary>
    public bool[]? SpotRouteCertified { get; init; }

    /// <summary>Compatibilidade de papel por spot (null = não avaliada ⇒ não bloqueia).</summary>
    public bool[]? SpotRoleCompatible { get; init; }

    /// <summary>Top-1 do decoder independente de setor (índice 0..4).</summary>
    public int IndependentSectorTop1Index { get; init; } = -1;

    /// <summary>Top-1 do decoder independente de spot (índice 0..52).</summary>
    public int IndependentSpotTop1Index { get; init; } = -1;

    /// <summary>Peso do termo de setor (grade offline; 1.0 no caminho live).</summary>
    public float Alpha { get; init; } = JointSectorSpotDecoder.DefaultAlpha;

    /// <summary>Peso do termo de spot (grade offline; 1.0 no caminho live).</summary>
    public float Beta { get; init; } = JointSectorSpotDecoder.DefaultBeta;
}

public sealed record JointDecoderCandidate(
    int SpotIndex,
    string SpotId,
    string CanonicalSector,
    int SectorIndex,
    float SectorProbability,
    float SpotProbability,
    float JointScore);

/// <summary>MARCO 2B.10.4 §4 — resultado auditável do decoder conjunto (Shadow-only).</summary>
public sealed record JointDecoderResult
{
    public bool Success { get; init; }
    public string Reason { get; init; } = string.Empty;

    public int SelectedSpotIndex { get; init; } = -1;
    public string SelectedSpotId { get; init; } = string.Empty;
    public string SelectedSector { get; init; } = string.Empty;
    public int SelectedSectorIndex { get; init; } = -1;

    public float JointScore { get; init; }
    public float SecondJointScore { get; init; }
    public float JointMargin { get; init; }
    public float SelectedSectorProbability { get; init; }
    public float SelectedSpotProbability { get; init; }
    public float ProbabilitySacrificeSector { get; init; }
    public float ProbabilitySacrificeSpot { get; init; }

    public int EligibleCandidateCount { get; init; }
    public int PhysicallyBlockedCount { get; init; }

    public int IndependentSectorTop1Index { get; init; } = -1;
    public int IndependentSpotTop1Index { get; init; } = -1;
    public string IndependentSectorLabel { get; init; } = string.Empty;
    public string IndependentSpotCanonicalSector { get; init; } = string.Empty;
    public bool IndependentPairCompatible { get; init; }
    public int IndependentSpotJointRank { get; init; }

    /// <summary>Rank (1-based) do primeiro spot cujo setor canônico é o top-1 do setor; 0 = nenhum.</summary>
    public int FirstCoherentRank { get; init; }
    public int FirstCoherentSpotIndex { get; init; } = -1;
    public string FirstCoherentSpotId { get; init; } = string.Empty;

    public IReadOnlyList<JointDecoderCandidate> Ranking { get; init; } = Array.Empty<JointDecoderCandidate>();
}

/// <summary>
/// MARCO 2B.10.4 §3 — decodificação conjunta setor↔spot.
/// Coerência por construção: o setor escolhido é SEMPRE o setor canônico do spot escolhido.
/// Não concede autoridade, não altera thresholds e não substitui o decoder independente.
/// </summary>
public static class JointSectorSpotDecoder
{
    public const float DefaultAlpha = 1.0f;
    public const float DefaultBeta = 1.0f;
    public const float Epsilon = 1e-6f;

    public const string ReasonOk = "OK";
    public const string ReasonNoEligibleCandidate = "NO_ELIGIBLE_CANDIDATE";
    public const string ReasonDegenerateSectorProbability = "SECTOR_PROBABILITY_ZERO";
    public const string ReasonDegenerateSpotProbability = "SPOT_PROBABILITY_ZERO";
    public const string ReasonContractMismatch = "CONTRACT_SHAPE_MISMATCH";

    private static bool[]? MergeMask(bool[]? baseMask, bool[]? filter, int count)
    {
        if (baseMask == null) return filter;
        if (filter == null) return baseMask;
        var merged = new bool[count];
        for (int i = 0; i < count; i++)
        {
            merged[i] = baseMask[i] && (i >= filter.Length || filter[i]);
        }
        return merged;
    }

    /// <summary>Constrói a lista ordenada de candidatos fisicamente válidos com score conjunto.</summary>
    public static List<JointDecoderCandidate> BuildRanking(JointDecoderInput input)
    {
        int spotCount = PositioningTransformerContract.CandidateSpotCount;
        var ranking = new List<JointDecoderCandidate>(spotCount);
        if (input == null ||
            input.SectorProbabilities.Length < 5 ||
            input.SpotProbabilities.Length < spotCount ||
            input.SpotCanonicalSectors.Length < spotCount ||
            input.SpotEligible.Length < spotCount)
        {
            return ranking;
        }

        bool[] eligible = MergeMask(input.SpotEligible, input.SpotReachable, spotCount) ?? input.SpotEligible;
        eligible = MergeMask(eligible, input.SpotRouteCertified, spotCount) ?? eligible;
        eligible = MergeMask(eligible, input.SpotRoleCompatible, spotCount) ?? eligible;

        double alpha = Math.Max(0.0, input.Alpha);
        double beta = Math.Max(0.0, input.Beta);

        for (int i = 0; i < spotCount; i++)
        {
            if (!eligible[i]) continue;
            string sector = input.SpotCanonicalSectors[i];
            int sectorIndex = SectorIndexOf(sector);
            if (sectorIndex < 0) continue;

            float pSector = input.SectorProbabilities[sectorIndex];
            float pSpot = input.SpotProbabilities[i];
            double score = alpha * Math.Log(Math.Max(Epsilon, (double)pSector)) +
                           beta * Math.Log(Math.Max(Epsilon, (double)pSpot));
            ranking.Add(new JointDecoderCandidate(
                i,
                PositioningSpotSemanticContract.CanonicalSpotIds[i],
                sector,
                sectorIndex,
                pSector,
                pSpot,
                (float)score));
        }

        ranking.Sort((a, b) =>
        {
            int cmp = b.JointScore.CompareTo(a.JointScore);
            if (cmp != 0) return cmp;
            cmp = b.SpotProbability.CompareTo(a.SpotProbability);
            if (cmp != 0) return cmp;
            return a.SpotIndex.CompareTo(b.SpotIndex);
        });
        return ranking;
    }

    public static int SectorIndexOf(string? sector)
    {
        return sector switch
        {
            "A" => (int)NextSectorKind.A,
            "B" => (int)NextSectorKind.B,
            "MID" => (int)NextSectorKind.MID,
            "CT" => (int)NextSectorKind.CT,
            "T" => (int)NextSectorKind.T,
            _ => -1
        };
    }

    public static JointDecoderResult Decode(JointDecoderInput input)
    {
        if (input == null ||
            input.SectorProbabilities.Length < 5 ||
            input.SpotProbabilities.Length < PositioningTransformerContract.CandidateSpotCount ||
            input.SpotCanonicalSectors.Length < PositioningTransformerContract.CandidateSpotCount ||
            input.SpotEligible.Length < PositioningTransformerContract.CandidateSpotCount)
        {
            return new JointDecoderResult { Success = false, Reason = ReasonContractMismatch };
        }

        var ranking = BuildRanking(input);
        string independentSector = input.IndependentSectorTop1Index >= 0 && input.IndependentSectorTop1Index < 5
            ? ((NextSectorKind)input.IndependentSectorTop1Index).ToString()
            : string.Empty;
        string independentSpotSector = input.IndependentSpotTop1Index >= 0 &&
                                       input.IndependentSpotTop1Index < input.SpotCanonicalSectors.Length
            ? input.SpotCanonicalSectors[input.IndependentSpotTop1Index]
            : string.Empty;
        bool independentCompatible = !string.IsNullOrEmpty(independentSector) &&
                                     string.Equals(independentSector, independentSpotSector, StringComparison.Ordinal);

        float independentSectorProb = input.IndependentSectorTop1Index >= 0 && input.IndependentSectorTop1Index < 5
            ? input.SectorProbabilities[input.IndependentSectorTop1Index]
            : 0f;
        float independentSpotProb = input.IndependentSpotTop1Index >= 0 &&
                                    input.IndependentSpotTop1Index < input.SpotProbabilities.Length
            ? input.SpotProbabilities[input.IndependentSpotTop1Index]
            : 0f;

        int independentSpotRank = 0;
        for (int r = 0; r < ranking.Count; r++)
        {
            if (ranking[r].SpotIndex == input.IndependentSpotTop1Index) { independentSpotRank = r + 1; break; }
        }

        int firstCoherentRank = 0;
        int firstCoherentSpotIndex = -1;
        string firstCoherentSpotId = string.Empty;
        if (!string.IsNullOrEmpty(independentSector))
        {
            for (int r = 0; r < ranking.Count; r++)
            {
                if (string.Equals(ranking[r].CanonicalSector, independentSector, StringComparison.Ordinal))
                {
                    firstCoherentRank = r + 1;
                    firstCoherentSpotIndex = ranking[r].SpotIndex;
                    firstCoherentSpotId = ranking[r].SpotId;
                    break;
                }
            }
        }

        // Contagem de spots bloqueados apenas por física/papel (diagnóstico de §6 Q8).
        int eligibleMaskCount = 0, physicallyBlocked = 0;
        for (int i = 0; i < PositioningTransformerContract.CandidateSpotCount; i++)
        {
            if (input.SpotEligible[i]) eligibleMaskCount++;
        }
        physicallyBlocked = Math.Max(0, eligibleMaskCount - ranking.Count);

        if (ranking.Count == 0)
        {
            return new JointDecoderResult
            {
                Success = false,
                Reason = ReasonNoEligibleCandidate,
                EligibleCandidateCount = eligibleMaskCount,
                PhysicallyBlockedCount = physicallyBlocked,
                IndependentSectorTop1Index = input.IndependentSectorTop1Index,
                IndependentSpotTop1Index = input.IndependentSpotTop1Index,
                IndependentSectorLabel = independentSector,
                IndependentSpotCanonicalSector = independentSpotSector,
                IndependentPairCompatible = independentCompatible,
                IndependentSpotJointRank = independentSpotRank,
                FirstCoherentRank = firstCoherentRank,
                FirstCoherentSpotIndex = firstCoherentSpotIndex,
                FirstCoherentSpotId = firstCoherentSpotId,
                Ranking = ranking
            };
        }

        var best = ranking[0];
        float secondScore = ranking.Count > 1 ? ranking[1].JointScore : float.NegativeInfinity;

        // Guardas de degeneração EXATAS (não são thresholds operacionais):
        // probabilidade zero significa classe mascarada ou suporte nulo — o par não deve ser forçado.
        if (best.SectorProbability <= 0f)
        {
            return new JointDecoderResult
            {
                Success = false,
                Reason = ReasonDegenerateSectorProbability,
                SelectedSpotIndex = best.SpotIndex,
                SelectedSpotId = best.SpotId,
                SelectedSector = best.CanonicalSector,
                SelectedSectorIndex = best.SectorIndex,
                JointScore = best.JointScore,
                SelectedSectorProbability = best.SectorProbability,
                SelectedSpotProbability = best.SpotProbability,
                EligibleCandidateCount = eligibleMaskCount,
                PhysicallyBlockedCount = physicallyBlocked,
                IndependentSectorTop1Index = input.IndependentSectorTop1Index,
                IndependentSpotTop1Index = input.IndependentSpotTop1Index,
                IndependentSectorLabel = independentSector,
                IndependentSpotCanonicalSector = independentSpotSector,
                IndependentPairCompatible = independentCompatible,
                IndependentSpotJointRank = independentSpotRank,
                FirstCoherentRank = firstCoherentRank,
                FirstCoherentSpotIndex = firstCoherentSpotIndex,
                FirstCoherentSpotId = firstCoherentSpotId,
                ProbabilitySacrificeSector = independentSectorProb - best.SectorProbability,
                ProbabilitySacrificeSpot = independentSpotProb - best.SpotProbability,
                Ranking = ranking
            };
        }
        if (best.SpotProbability <= 0f)
        {
            return new JointDecoderResult
            {
                Success = false,
                Reason = ReasonDegenerateSpotProbability,
                SelectedSpotIndex = best.SpotIndex,
                SelectedSpotId = best.SpotId,
                SelectedSector = best.CanonicalSector,
                SelectedSectorIndex = best.SectorIndex,
                JointScore = best.JointScore,
                SelectedSectorProbability = best.SectorProbability,
                SelectedSpotProbability = best.SpotProbability,
                EligibleCandidateCount = eligibleMaskCount,
                PhysicallyBlockedCount = physicallyBlocked,
                IndependentSectorTop1Index = input.IndependentSectorTop1Index,
                IndependentSpotTop1Index = input.IndependentSpotTop1Index,
                IndependentSectorLabel = independentSector,
                IndependentSpotCanonicalSector = independentSpotSector,
                IndependentPairCompatible = independentCompatible,
                IndependentSpotJointRank = independentSpotRank,
                FirstCoherentRank = firstCoherentRank,
                FirstCoherentSpotIndex = firstCoherentSpotIndex,
                FirstCoherentSpotId = firstCoherentSpotId,
                ProbabilitySacrificeSector = independentSectorProb - best.SectorProbability,
                ProbabilitySacrificeSpot = independentSpotProb - best.SpotProbability,
                Ranking = ranking
            };
        }

        return new JointDecoderResult
        {
            Success = true,
            Reason = ReasonOk,
            SelectedSpotIndex = best.SpotIndex,
            SelectedSpotId = best.SpotId,
            SelectedSector = best.CanonicalSector,
            SelectedSectorIndex = best.SectorIndex,
            JointScore = best.JointScore,
            SecondJointScore = float.IsNegativeInfinity(secondScore) ? best.JointScore : secondScore,
            JointMargin = float.IsNegativeInfinity(secondScore) ? 1.0f : best.JointScore - secondScore,
            SelectedSectorProbability = best.SectorProbability,
            SelectedSpotProbability = best.SpotProbability,
            ProbabilitySacrificeSector = independentSectorProb - best.SectorProbability,
            ProbabilitySacrificeSpot = independentSpotProb - best.SpotProbability,
            EligibleCandidateCount = eligibleMaskCount,
            PhysicallyBlockedCount = physicallyBlocked,
            IndependentSectorTop1Index = input.IndependentSectorTop1Index,
            IndependentSpotTop1Index = input.IndependentSpotTop1Index,
            IndependentSectorLabel = independentSector,
            IndependentSpotCanonicalSector = independentSpotSector,
            IndependentPairCompatible = independentCompatible,
            IndependentSpotJointRank = independentSpotRank,
            FirstCoherentRank = firstCoherentRank,
            FirstCoherentSpotIndex = firstCoherentSpotIndex,
            FirstCoherentSpotId = firstCoherentSpotId,
            Ranking = ranking
        };
    }
}
