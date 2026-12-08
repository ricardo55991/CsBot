using System;

namespace CsBotManager;

/// <summary>
/// Categorias canonicas de rejeicao do funil de admissao CT_SINGLE (Marco 2B.10.17.9 §FASE D).
/// O mapeamento e puro, determinístico e nao altera nenhuma politica de admissao.
/// </summary>
public enum AdmissionRejectionCategory
{
    UNKNOWN = 0,
    GRANT_WINDOW_EXPIRED,
    TIME_BUDGET_INSUFFICIENT,
    SAFE_REDIRECT_UNAVAILABLE,
    CONTEXT_UNKNOWN,
    ENTRY_CERTIFICATION_BLOCKED,
    CONFIDENCE_INSUFFICIENT,
    STABILITY_INSUFFICIENT,
    NATURAL_SAMPLE_VARIATION
}

/// <summary>
/// Tradutor unico dos motivos brutos de rejeicao observados em runtime autoritativo para as
/// categorias canonicas da FASE D. Garante que nenhuma rejeicao real permaneca UNKNOWN.
/// </summary>
public static class PositioningV3AdmissionRejectionCategorizer
{
    public const string GrantWindowInsufficientForHandoff = "GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF";
    public const string RoundAlreadyGranted = "ROUND_ALREADY_GRANTED";
    public const string GrantTimeBudgetInsufficient = "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT";
    public const string SafeRedirectBlockedPrefix = "SAFE_REDIRECT_BLOCKED";
    public const string NeuralUtilityContextUnknown = "NEURAL_UTILITY_CONTEXT_UNKNOWN";
    public const string NeuralNoValidCandidate = "NEURAL_NO_VALID_CANDIDATE";
    public const string GrantEntrySegmentNotCertifiedPrefix = "GRANT_ENTRY_SEGMENT_NOT_CERTIFIED";
    public const string NeuralRouteNotCertified = "NEURAL_ROUTE_NOT_CERTIFIED";
    public const string SpotConfidenceBelowThreshold = "SPOT_CONF_BELOW_THRESHOLD";
    public const string ConfidenceOrStabilityFailed = "CONFIDENCE_OR_STABILITY_FAILED";
    public const string LostByCandidateOrder = "LOST_BY_CANDIDATE_ORDER";

    /// <summary>
    /// Mapeia um motivo bruto para a categoria canonica.
    /// <paramref name="jointScoreMargin"/> so e consultado em CONFIDENCE_OR_STABILITY_FAILED.
    /// </summary>
    public static AdmissionRejectionCategory Categorize(
        string? reason,
        double jointScoreMargin = double.NaN,
        double jointScoreMarginThreshold = 0.30)
    {
        if (string.IsNullOrWhiteSpace(reason)) return AdmissionRejectionCategory.UNKNOWN;
        string r = reason.Trim();

        if (string.Equals(r, GrantWindowInsufficientForHandoff, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.GRANT_WINDOW_EXPIRED;
        if (string.Equals(r, RoundAlreadyGranted, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.GRANT_WINDOW_EXPIRED;
        if (string.Equals(r, GrantTimeBudgetInsufficient, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.TIME_BUDGET_INSUFFICIENT;
        if (r.StartsWith(SafeRedirectBlockedPrefix, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.SAFE_REDIRECT_UNAVAILABLE;
        if (string.Equals(r, NeuralUtilityContextUnknown, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.CONTEXT_UNKNOWN;
        if (string.Equals(r, NeuralNoValidCandidate, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.CONTEXT_UNKNOWN;
        if (r.StartsWith(GrantEntrySegmentNotCertifiedPrefix, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.ENTRY_CERTIFICATION_BLOCKED;
        if (string.Equals(r, NeuralRouteNotCertified, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.ENTRY_CERTIFICATION_BLOCKED;
        if (string.Equals(r, SpotConfidenceBelowThreshold, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.CONFIDENCE_INSUFFICIENT;
        if (string.Equals(r, ConfidenceOrStabilityFailed, StringComparison.OrdinalIgnoreCase))
        {
            if (!double.IsNaN(jointScoreMargin) && jointScoreMargin < jointScoreMarginThreshold)
                return AdmissionRejectionCategory.CONFIDENCE_INSUFFICIENT;
            return AdmissionRejectionCategory.STABILITY_INSUFFICIENT;
        }
        if (string.Equals(r, LostByCandidateOrder, StringComparison.OrdinalIgnoreCase))
            return AdmissionRejectionCategory.NATURAL_SAMPLE_VARIATION;

        return AdmissionRejectionCategory.UNKNOWN;
    }

    /// <summary>
    /// Categorias que exigem acao de politica. Variacao natural da amostra nunca exige patch.
    /// </summary>
    public static bool IsPolicyAffecting(AdmissionRejectionCategory category) =>
        category is not (AdmissionRejectionCategory.NATURAL_SAMPLE_VARIATION
            or AdmissionRejectionCategory.UNKNOWN);

    public static string ToContractLabel(AdmissionRejectionCategory category) => category switch
    {
        AdmissionRejectionCategory.GRANT_WINDOW_EXPIRED => "GRANT_WINDOW_EXPIRED",
        AdmissionRejectionCategory.TIME_BUDGET_INSUFFICIENT => "TIME_BUDGET_INSUFFICIENT",
        AdmissionRejectionCategory.SAFE_REDIRECT_UNAVAILABLE => "SAFE_REDIRECT_UNAVAILABLE",
        AdmissionRejectionCategory.CONTEXT_UNKNOWN => "CONTEXT_UNKNOWN",
        AdmissionRejectionCategory.ENTRY_CERTIFICATION_BLOCKED => "ENTRY_CERTIFICATION_BLOCKED",
        AdmissionRejectionCategory.CONFIDENCE_INSUFFICIENT => "CONFIDENCE_INSUFFICIENT",
        AdmissionRejectionCategory.STABILITY_INSUFFICIENT => "STABILITY_INSUFFICIENT",
        AdmissionRejectionCategory.NATURAL_SAMPLE_VARIATION => "NATURAL_SAMPLE_VARIATION",
        _ => "UNKNOWN"
    };
}
