namespace CsBotManager.PositioningV4.Contracts;

/// <summary>
/// Classificação compartilhada e enxuta de fases de autoridade entre V3 e V4 (MOD-03),
/// sem unificar as máquinas de estado independentes de CT/TR/V3.
/// </summary>
public enum PositioningAuthorityPhaseKind
{
    Inactive = 0,
    Preparing = 1,
    Active = 2,
    HandingOff = 3,
    Completed = 4,
    Cancelled = 5
}

/// <summary>
/// Resumo somente-leitura comum para telemetria e auditoria de leases de autoridade V3/V4 (MOD-03).
/// </summary>
public interface IPositioningAuthorityLeaseSummary
{
    string OwnerLabel { get; }
    int Slot { get; }
    bool IsActive { get; }
    PositioningAuthorityPhaseKind PhaseKind { get; }
}

public sealed record PositioningAuthorityLeaseSnapshot(
    string OwnerLabel,
    int Slot,
    bool IsActive,
    PositioningAuthorityPhaseKind PhaseKind,
    string? PlanHash = null) : IPositioningAuthorityLeaseSummary;
