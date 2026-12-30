namespace CsBotManager.Utility;

/// <summary>
/// Parâmetros táticos centralizados e calibráveis para Frentes A → D (Ajuste Obrigatório D).
/// Nenhum valor abaixo é uma regra universal imutável: pode ser ajustado por mapa/contexto ou telemetria real.
/// </summary>
public sealed class TacticalUtilityTuningConfig
{
    public static TacticalUtilityTuningConfig Default { get; } = new();

    // --- Frente A: Precisão e re-aproximação no StandSpot ---
    public int MaxStandSpotReApproachAttempts { get; set; } = 1;
    public float MaxReApproachExtraDistanceUnits { get; set; } = 96.0f;
    public float SettleSpeedThresholdUnitsPerSec { get; set; } = 12.0f;

    // --- Frente B: Economia coletiva TR e preservação ---
    public int CollectiveEcoIndividualReserveFloor { get; set; } = 4200;
    public int RifleDropDonorMinReserve { get; set; } = 2000;
    public int MinReserveForPostPlantMolotovHold { get; set; } = 1;
    public int ForceBuySmokeBudgetFloor { get; set; } = 2150;

    // --- Frente C: Sincronização de executes TR por eventos reais ---
    public float ExecuteSmokeSyncTimeoutSeconds { get; set; } = 5.5f;
    public float ExecuteFlashAfterSmokeLeadSeconds { get; set; } = 0.35f;
    public float ExecuteFlashFallbackAfterThrowSeconds { get; set; } = 1.65f;
    public float ExecutePivotMinRoundTimeSeconds { get; set; } = 32.0f;
    public int ExecutePivotMinAliveTrs { get; set; } = 3;
    public float EntryTraderSpacingMinUnits { get; set; } = 120.0f;
    public float EntryTraderSpacingMaxUnits { get; set; } = 240.0f;

    // --- Frente D: Cadeia defensiva auditiva CT ---
    public float AudioClusterWindowSeconds { get; set; } = 3.2f;
    public float AudioDistinctSourceMinSepUnits { get; set; } = 165.0f;
    public float AudioDistinctSourceSimultaneousDtSec { get; set; } = 0.50f;
    public float AudioSharedCalloutDelaySeconds { get; set; } = 0.40f;
    public float CloseThreatSurvivalDistanceUnits { get; set; } = 420.0f;
    public float RecentVisualThreatSeconds { get; set; } = 2.0f;
    public float FakeAntiRotateWindowSeconds { get; set; } = 5.0f;
    public int RushConfirmedDistinctSources { get; set; } = 3;
    public float ContainmentUtilityCooldownSeconds { get; set; } = 10.0f;
    public float CoveringAllyMaxDistanceUnits { get; set; } = 550.0f;
    public float SustainedSingleMinCueCount { get; set; } = 3;
}
