using System;

namespace CsBotManager.PositioningV4;

public enum PositioningV4WeaponState
{
    KNIFE_ALLOWED = 0,
    PRIMARY_REQUIRED = 1,
    IMMEDIATE_PRIMARY = 2,
    WEAPON_POLICY_CANCELLED = 3,
}

public sealed record WeaponPolicyInput(
    PositioningV4ExecutionPhase Phase,
    bool InsideCertifiedSafeRegion,
    bool EnemyVisible,
    bool HasContact,
    bool TookDamage,
    bool CriticalSound,
    bool PlantIntent,
    bool IncompatibleCarrier,
    bool InsideOrApproachingChoke,
    bool InsideRiskBoundary,
    double RemainingMsToRiskBoundary,
    string ActiveWeaponDesignerName,
    bool DeployCompletedCurrentTick);

public sealed record WeaponPolicyDecision(
    PositioningV4WeaponState State,
    bool AllowKnife,
    bool RequirePrimarySwitch,
    bool PrimaryReadyConfirmed,
    bool MustCancelFailClosed,
    string Reason);

/// <summary>
/// Fase 5: Politica explicita de armas do Positioning V4 (zero suposicao de troca automatica nativa).
/// Garante zero entrada em choke/staging/V3 com faca e cancelamento fail-closed se arma primaria
/// nao estiver confirmada pronta no forced_primary_deadline.
/// </summary>
public sealed class PositioningV4WeaponPolicyController
{
    public const double WeaponSwitchLeadTimeMs = 1200.0;

    public static bool IsKnife(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (name.Contains("knife", StringComparison.OrdinalIgnoreCase) || name.Contains("bayonet", StringComparison.OrdinalIgnoreCase));

    public static bool IsGrenadeOrC4(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (name.Contains("grenade", StringComparison.OrdinalIgnoreCase)
         || name.Contains("flashbang", StringComparison.OrdinalIgnoreCase)
         || name.Contains("molotov", StringComparison.OrdinalIgnoreCase)
         || name.Contains("decoy", StringComparison.OrdinalIgnoreCase)
         || name.Contains("c4", StringComparison.OrdinalIgnoreCase));

    public static bool IsPrimaryOrSecondaryFirearmReady(string? designerName, bool deployCompletedCurrentTick)
    {
        if (string.IsNullOrWhiteSpace(designerName)) return false;
        if (IsKnife(designerName) || IsGrenadeOrC4(designerName)) return false;
        return (CombatAdapter.IsPrimaryWeapon(designerName) || CombatAdapter.IsSecondaryWeapon(designerName))
               && deployCompletedCurrentTick;
    }

    public WeaponPolicyDecision Evaluate(WeaponPolicyInput inp)
    {
        bool primaryReady = IsPrimaryOrSecondaryFirearmReady(inp.ActiveWeaponDesignerName, inp.DeployCompletedCurrentTick);

        // Eventos hostis exigem IMMEDIATE_PRIMARY (e cancelamento fail-closed no coordenador)
        if (inp.EnemyVisible || inp.HasContact || inp.TookDamage || inp.CriticalSound || inp.PlantIntent || inp.IncompatibleCarrier)
        {
            return new WeaponPolicyDecision(
                PositioningV4WeaponState.IMMEDIATE_PRIMARY,
                AllowKnife: false,
                RequirePrimarySwitch: !primaryReady,
                PrimaryReadyConfirmed: primaryReady,
                MustCancelFailClosed: true,
                Reason: "HOSTILE_OR_OBJECTIVE_PREEMPT");
        }

        // Fronteira de risco / choke / fases apos OPENING_TRANSIT -> PRIMARY_REQUIRED estrito
        bool atRiskOrPostOpening =
            inp.Phase != PositioningV4ExecutionPhase.OPENING_TRANSIT
            || inp.InsideOrApproachingChoke
            || inp.InsideRiskBoundary;

        if (atRiskOrPostOpening)
        {
            if (!primaryReady && (inp.InsideOrApproachingChoke || inp.InsideRiskBoundary
                || inp.Phase >= PositioningV4ExecutionPhase.STAGING_READY))
            {
                return new WeaponPolicyDecision(
                    PositioningV4WeaponState.WEAPON_POLICY_CANCELLED,
                    AllowKnife: false,
                    RequirePrimarySwitch: true,
                    PrimaryReadyConfirmed: false,
                    MustCancelFailClosed: true,
                    Reason: "WEAPON_PRIMARY_NOT_READY_AT_RISK_DEADLINE");
            }

            return new WeaponPolicyDecision(
                PositioningV4WeaponState.PRIMARY_REQUIRED,
                AllowKnife: false,
                RequirePrimarySwitch: !primaryReady,
                PrimaryReadyConfirmed: primaryReady,
                MustCancelFailClosed: false,
                Reason: primaryReady ? "PRIMARY_CONFIRMED_READY" : "SWITCHING_TO_PRIMARY_BEFORE_RISK");
        }

        // Fase OPENING_TRANSIT: avaliar todas as 11 condicoes cumulativas para KNIFE_ALLOWED
        if (inp.InsideCertifiedSafeRegion && inp.RemainingMsToRiskBoundary >= WeaponSwitchLeadTimeMs)
        {
            return new WeaponPolicyDecision(
                PositioningV4WeaponState.KNIFE_ALLOWED,
                AllowKnife: true,
                RequirePrimarySwitch: false,
                PrimaryReadyConfirmed: primaryReady,
                MustCancelFailClosed: false,
                Reason: "ALL_11_KNIFE_ALLOWED_GATES_SATISFIED");
        }

        // Dentro da janela de lead time (< 1200ms da risk boundary) -> iniciar troca imediata para primaria
        return new WeaponPolicyDecision(
            PositioningV4WeaponState.PRIMARY_REQUIRED,
            AllowKnife: false,
            RequirePrimarySwitch: !primaryReady,
            PrimaryReadyConfirmed: primaryReady,
            MustCancelFailClosed: false,
            Reason: "LEAD_TIME_PRIMARY_SWITCH_WINDOW");
    }
}
