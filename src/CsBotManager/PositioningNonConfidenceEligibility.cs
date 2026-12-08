namespace CsBotManager;

/// <summary>
/// Entrada de elegibilidade técnica usada na calibração (MARCO 2B.10.3).
/// Separar as famílias de confiança é obrigatório: a grade de thresholds é
/// simulada sobre <see cref="NonConfidenceEligibilityResult.NonConfidenceEligibleNoConfidence"/>.
/// </summary>
public sealed record NonConfidenceEligibilityInput
{
    public bool SideValid { get; init; }
    public bool IndexValid { get; init; }
    public bool SectorSpotCoherent { get; init; }
    public bool SpotCtAllowed { get; init; }
    public bool RoleKnown { get; init; }
    public bool RoleCompatible { get; init; }
    public bool UtilityContextAvailable { get; init; }
    public bool DynamicContextKnown { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
    public bool SafeRedirectAvailable { get; init; }
    public bool SafeRedirectPointNotPassed { get; init; }
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool QueueHoldCritical { get; init; }
    public bool PortalTraversalActive { get; init; }
    public bool RecoveryActive { get; init; }
    public int WindowSampleCount { get; init; }
    public int StableSectorCount { get; init; }
    public int StableSpotCount { get; init; }
    public bool WithinGrantWindow { get; init; }
    public bool TeamDistributionAccepted { get; init; }

    // famílias de confiança (avaliadas em separado)
    public bool StateConfidencePass { get; init; }
    public bool SectorConfidencePass { get; init; }
    public bool SpotConfidencePass { get; init; }
    public bool MarginPass { get; init; }
    public float Margin { get; init; }
}

/// <summary>Resultado da elegibilidade técnica, com as famílias de confiança separadas.</summary>
public sealed record NonConfidenceEligibilityResult
{
    /// <summary>Leitura literal do §8: todos os gates, incluindo margem &gt;= 0.10.</summary>
    public bool NonConfidenceEligibleLiteral { get; init; }

    /// <summary>Sem as quatro famílias de confiança (state/sector/spot/margin). Base da grade.</summary>
    public bool NonConfidenceEligibleNoConfidence { get; init; }

    /// <summary>Passa em tudo que não é confiança e falha apenas em &gt;= 1 família de confiança.</summary>
    public bool ConfidenceOnlyBlocked { get; init; }

    public bool AllConfidencePass { get; init; }
    public IReadOnlyList<string> FailedNonConfidenceGates { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FailedConfidenceFamilies { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Calcula a elegibilidade técnica separando gates físicos/táticos das famílias de confiança.
/// Nenhum threshold é lido aqui: as famílias chegam já avaliadas.
/// </summary>
public static class PositioningNonConfidenceEligibility
{
    public static NonConfidenceEligibilityResult Evaluate(NonConfidenceEligibilityInput input)
    {
        var gates = new List<string>();

        if (!input.SideValid) gates.Add("NEURAL_SIDE_MASK_REJECTED");
        if (!input.IndexValid) gates.Add("NEURAL_SPOT_NOT_IN_CONTRACT");
        if (!input.SectorSpotCoherent) gates.Add("NEURAL_SPOT_SECTOR_MISMATCH");
        if (!input.SpotCtAllowed) gates.Add("NEURAL_SPOT_NOT_CT_ALLOWED");
        if (!input.RoleKnown) gates.Add("NEURAL_ROLE_UNKNOWN");
        else if (!input.RoleCompatible) gates.Add("NEURAL_ROLE_INCOMPATIBLE");
        if (!input.UtilityContextAvailable) gates.Add("NEURAL_UTILITY_CONTEXT_UNKNOWN");
        if (!input.DynamicContextKnown) gates.Add("NEURAL_DYNAMIC_CONTEXT_UNKNOWN");
        if (!input.SpotReachable) gates.Add("NEURAL_SPOT_UNREACHABLE");
        if (!input.RouteCertified) gates.Add("NEURAL_ROUTE_NOT_CERTIFIED");
        if (!input.SafeRedirectAvailable) gates.Add("NEURAL_SAFE_REDIRECT_UNAVAILABLE");
        if (!input.SafeRedirectPointNotPassed) gates.Add("NEURAL_SAFE_REDIRECT_POINT_PASSED");
        if (input.HasContact) gates.Add("NEURAL_CONTACT_ACTIVE");
        if (input.TookDamage) gates.Add("NEURAL_TOOK_DAMAGE");
        if (input.HostileUtility) gates.Add("NEURAL_HOSTILE_UTILITY_ACTIVE");
        if (input.InCombat) gates.Add("NEURAL_IN_COMBAT");
        if (input.PlanChangedRecently) gates.Add("NEURAL_PLAN_CHANGED_RECENTLY");
        if (input.RoleChangedRecently) gates.Add("NEURAL_ROLE_CHANGED_RECENTLY");
        if (input.QueueHoldCritical) gates.Add("NEURAL_QUEUE_HOLD_CRITICAL");
        if (input.PortalTraversalActive) gates.Add("NEURAL_PORTAL_TRAVERSAL_ACTIVE");
        if (input.RecoveryActive) gates.Add("NEURAL_RECOVERY_ACTIVE");
        if (input.WindowSampleCount < 5) gates.Add("NEURAL_WINDOW_WARMING_UP");
        else
        {
            if (input.StableSectorCount < 4) gates.Add("NEURAL_SECTOR_UNSTABLE");
            if (input.StableSpotCount < 3) gates.Add("NEURAL_SPOT_UNSTABLE");
        }
        if (!input.WithinGrantWindow) gates.Add("NEURAL_GRANT_WINDOW_EXPIRED");
        if (!input.TeamDistributionAccepted) gates.Add("TEAM_DISTRIBUTION_GATE_REJECTED");

        var confidence = new List<string>();
        if (!input.StateConfidencePass) confidence.Add("STATE_CONFIDENCE");
        if (!input.SectorConfidencePass) confidence.Add("SECTOR_CONFIDENCE");
        if (!input.SpotConfidencePass) confidence.Add("SPOT_CONFIDENCE");
        if (!input.MarginPass) confidence.Add("MARGIN");

        bool noConfidence = gates.Count == 0;
        bool allConfidence = confidence.Count == 0;

        return new NonConfidenceEligibilityResult
        {
            NonConfidenceEligibleNoConfidence = noConfidence,
            NonConfidenceEligibleLiteral = noConfidence && input.MarginPass,
            ConfidenceOnlyBlocked = noConfidence && !allConfidence,
            AllConfidencePass = allConfidence,
            FailedNonConfidenceGates = gates,
            FailedConfidenceFamilies = confidence
        };
    }
}
