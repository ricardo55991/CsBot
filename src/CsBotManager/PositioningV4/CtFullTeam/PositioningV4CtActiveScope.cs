using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtSpotScopeClassification
{
    ACTIVE_CERTIFIED,
    SHADOW_ONLY_PHYSICAL_RISK,
    EXCLUDED_SPECIAL_MOVEMENT,
    EXCLUDED_DEADLINE,
    EXCLUDED_EDGE_INSTABILITY,
    EXCLUDED_SPAWN_EGRESS_CONFLICT,
    NOT_OBSERVED,
    UNKNOWN,
}

/// <summary>
/// Separacao imutavel entre o catalogo disponivel de spots CT e o conjunto ativo fisicamente
/// certificado (exatamente 5 spots 2A/1Mid/2B dentro do limite congelado de 18.0s).
/// </summary>
public static class PositioningV4CtActiveScope
{
    public static readonly IReadOnlyDictionary<string, CtSpotScopeClassification> SpotClassifications =
        new Dictionary<string, CtSpotScopeClassification>(StringComparer.OrdinalIgnoreCase)
        {
            // Exatamente 5 spots ativos certificados (2A / 1Mid / 2B)
            ["a_triple_box_hold"] = CtSpotScopeClassification.ACTIVE_CERTIFIED,
            ["ct_retake_a_ticket_hold_ramp"] = CtSpotScopeClassification.ACTIVE_CERTIFIED,
            ["mid_connector_top_hold_underpass"] = CtSpotScopeClassification.ACTIVE_CERTIFIED,
            ["ct_b_site_market_crossfire_1868"] = CtSpotScopeClassification.ACTIVE_CERTIFIED,
            ["ct_retake_b_kitchen_entry"] = CtSpotScopeClassification.ACTIVE_CERTIFIED,

            // Demais spots preservados no catalogo, porem fora da execucao fisica ativa
            ["b_forest_bench_hold_apps"] = CtSpotScopeClassification.EXCLUDED_DEADLINE,
            ["a_shadow_under_palace"] = CtSpotScopeClassification.SHADOW_ONLY_PHYSICAL_RISK,
            ["mid_connector_top_stairs"] = CtSpotScopeClassification.SHADOW_ONLY_PHYSICAL_RISK,
            ["b_short_pillar_hold_apps"] = CtSpotScopeClassification.EXCLUDED_DEADLINE,
            ["ct_b_edward_under_apps"] = CtSpotScopeClassification.EXCLUDED_DEADLINE,
            ["ct_b_short_arch_hold_mid"] = CtSpotScopeClassification.EXCLUDED_DEADLINE,
            ["mid_catwalk_short"] = CtSpotScopeClassification.EXCLUDED_DEADLINE,
            ["ct_retake_a_stairs_clear_site"] = CtSpotScopeClassification.EXCLUDED_EDGE_INSTABILITY,
        };

    public static readonly IReadOnlySet<string> ActiveCertifiedSpotSet = new HashSet<string>(
        SpotClassifications.Where(kv => kv.Value == CtSpotScopeClassification.ACTIVE_CERTIFIED).Select(kv => kv.Key),
        StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<CtTeamIntent> ExecutableIntentions = new HashSet<CtTeamIntent>
    {
        CtTeamIntent.STANDARD_2A_1MID_2B,
        CtTeamIntent.PASSIVE_DEFAULT,
    };

    public static readonly IReadOnlySet<CtTeamIntent> ShadowOnlyIntentions = new HashSet<CtTeamIntent>
    {
        CtTeamIntent.A_HEAVY,
        CtTeamIntent.B_HEAVY,
        CtTeamIntent.MID_HEAVY,
        CtTeamIntent.AGGRESSIVE_MID_CONTROL,
        CtTeamIntent.A_RETAKE,
        CtTeamIntent.B_RETAKE,
        CtTeamIntent.SAVE_SETUP,
    };

    public static bool IsSpotActive(string spotId) =>
        !string.IsNullOrWhiteSpace(spotId) && ActiveCertifiedSpotSet.Contains(spotId);

    public static bool IsIntentionExecutable(CtTeamIntent intent) =>
        ExecutableIntentions.Contains(intent);

    public static bool IsIntentionShadowOnly(CtTeamIntent intent) =>
        ShadowOnlyIntentions.Contains(intent);

    public static CtSpotScopeClassification GetClassification(string spotId) =>
        SpotClassifications.TryGetValue(spotId, out var c) ? c : CtSpotScopeClassification.NOT_OBSERVED;
}
