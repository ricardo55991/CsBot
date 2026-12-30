using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4;

public enum PositioningV4WeaponReadinessState
{
    WEAPON_STATE_UNKNOWN = 0,
    KNIFE_ACTIVE_SAFE = 1,
    PRIMARY_SWITCH_REQUESTED = 2,
    PRIMARY_DEPLOYING = 3,
    PRIMARY_READY_CONFIRMED = 4,
    COMBAT_PREEMPTED = 5,
    WEAPON_SWITCH_FAILED = 6,
    WEAPON_AUTHORITY_RELEASED = 7,
}

public sealed record WeaponReadinessInput(
    int BotSlot,
    int Tick,
    PositioningV4ExecutionPhase Phase,
    bool InsideSafeRegion,
    bool InsideRiskOrChoke,
    double RemainingMsToRisk,
    string ActiveWeapon,
    uint ActiveWeaponHandle,
    int NextPrimaryAttackTick,
    bool AmmoOrSecondaryValid,
    bool CompetingWriterDetectedSinceConfirm,
    bool CombatPreempt);

public sealed record WeaponReadinessDecision(
    PositioningV4WeaponReadinessState State,
    bool AllowKnife,
    bool ShouldEmitSwitchCommand,
    bool PrimaryReadyConfirmed,
    bool MustCancelFailClosed,
    int StabilityTicks,
    int SelectionAttempts,
    string Reason);

public sealed record SuppressedWeaponWriteRecord(
    int BotSlot,
    int Tick,
    string WriterId,
    string Reason);

/// <summary>
/// Fase C (2B.12-R2): Contrato de autoridade exclusiva de arma para bots sob lease V4.
/// Bloqueia writers nao emergenciais (MobilityController, ThrowGrenade, CheckGrenadeEquipWatchdog,
/// EconomyManager, Canary legado) e permite preempcao apenas por evento real de combate/emergencia.
/// </summary>
public sealed class PositioningV4WeaponAuthorityLease
{
    public const int MaxSuppressedHistory = 512;
    private readonly HashSet<int> _ownedSlots = new();
    private int _pairSlotA = -1;
    private int _pairSlotB = -1;
    private readonly List<SuppressedWeaponWriteRecord> _suppressed = new();
    private int _suppressedCount;
    private readonly HashSet<int> _competingWriteFlaggedSlots = new();

    public int ActiveLeaseCount => _ownedSlots.Count;
    public int SuppressedCompetingWritesCount => _suppressedCount;
    public IReadOnlyList<SuppressedWeaponWriteRecord> SuppressedWrites => _suppressed;

    public void AcquireForPair(int slotA, int slotB, int tick)
    {
        _ownedSlots.Clear();
        _competingWriteFlaggedSlots.Clear();
        _pairSlotA = slotA;
        _pairSlotB = slotB;
        _ownedSlots.Add(slotA);
        _ownedSlots.Add(slotB);
    }

    public bool IsExclusiveOwner(int botSlot) => _ownedSlots.Contains(botSlot);

    /// <summary>
    /// Consulta pura (AUTH-03): não incrementa contadores nem adiciona registros em _suppressed.
    /// </summary>
    public bool CanExternalWriterModify(int botSlot, bool isCombatEmergency) =>
        !_ownedSlots.Contains(botSlot) || isCombatEmergency;

    public bool TryAuthorizeExternalWriter(int botSlot, string writerId, bool isCombatEmergency, int tick)
    {
        if (!_ownedSlots.Contains(botSlot))
            return true; // Bot nao esta sob lease V4 -> zero interferencia

        if (isCombatEmergency)
        {
            // Preempcao de combate autorizada (coordenador cancela V4 fail-closed e restaura Utility AI)
            return true;
        }

        _suppressedCount++;
        if (_suppressed.Count >= MaxSuppressedHistory)
        {
            _suppressed.RemoveAt(0);
        }
        _suppressed.Add(new SuppressedWeaponWriteRecord(botSlot, tick, writerId, "SUPPRESSED_BY_V4_WEAPON_AUTHORITY_LEASE"));
        return false;
    }

    public bool ConsumeCompetingWriteFlag(int botSlot) => _competingWriteFlaggedSlots.Remove(botSlot);

    public void SuspendSlot(int botSlot, int tick)
    {
        _ownedSlots.Remove(botSlot);
        _competingWriteFlaggedSlots.Remove(botSlot);
    }

    public bool ResumeSlot(int botSlot, int tick)
    {
        if (botSlot != _pairSlotA && botSlot != _pairSlotB)
            return false;
        _ownedSlots.Add(botSlot);
        _competingWriteFlaggedSlots.Remove(botSlot);
        return true;
    }

    public void ReleaseAll(int tick)
    {
        _ownedSlots.Clear();
        _competingWriteFlaggedSlots.Clear();
        _pairSlotA = -1;
        _pairSlotB = -1;
    }
}

/// <summary>
/// Fase D (2B.12-R2): Maquina de estados de 8 estados de troca e prontidao da arma primaria.
/// Exige arma de fogo valida + NextPrimaryAttackTick <= Tick + estabilidade >= 2 ticks +
/// throttle >= 250ms (16 ticks) + maximo 2 tentativas de selecao.
/// </summary>
public sealed class PositioningV4WeaponReadinessFsm
{
    public const double ObservedDeployP95Ms = 1050.0;
    public const double CommandLatencyMs = 47.0;
    public const double StabilityWindowMs = 32.0;
    public const double SafetyMarginMs = 520.0;
    public const double PredictivePrepWindowMs = 1650.0;
    public const double WeaponSwitchLeadTimeMs = 1200.0;
    public const int CommandThrottleTicks = 16; // 250ms @ 64Hz
    public const int RequiredStabilityTicks = 2;
    public const int MaxSelectionAttempts = 2;

    /// <summary>
    /// 2B.12-R4: Politica PRIMARY_FROM_FREEZE_END (padrao false = nao sacar faca em OPENING_TRANSIT,
    /// pois ApplyIsolatedMoveTo limita velocidade a 228 u/s independente da arma).
    /// </summary>
    public bool AllowKnifeDuringOpening { get; }

    public PositioningV4WeaponReadinessFsm(bool allowKnifeDuringOpening = false)
    {
        AllowKnifeDuringOpening = allowKnifeDuringOpening;
    }

    private sealed class BotWeaponTrack
    {
        public PositioningV4WeaponReadinessState State = PositioningV4WeaponReadinessState.WEAPON_STATE_UNKNOWN;
        public uint LastHandle;
        public int StabilityTicks;
        public int LastSwitchCmdTick = -9999;
        public int SelectionAttempts;
        public bool PrimaryPrepStarted;
    }

    private readonly Dictionary<int, BotWeaponTrack> _tracks = new();

    public void Reset() => _tracks.Clear();

    public void ReleaseSlot(int botSlot) => _tracks.Remove(botSlot);

    public WeaponReadinessDecision Evaluate(WeaponReadinessInput inp)
    {
        if (!_tracks.TryGetValue(inp.BotSlot, out var tr))
        {
            tr = new BotWeaponTrack();
            _tracks[inp.BotSlot] = tr;
        }

        if (inp.CombatPreempt)
        {
            tr.State = PositioningV4WeaponReadinessState.COMBAT_PREEMPTED;
            tr.StabilityTicks = 0;
            return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: false,
                PrimaryReadyConfirmed: false, MustCancelFailClosed: true,
                StabilityTicks: 0, SelectionAttempts: tr.SelectionAttempts, Reason: "COMBAT_PREEMPTED");
        }

        bool isAllowedFirearm = !string.IsNullOrWhiteSpace(inp.ActiveWeapon)
            && !PositioningV4WeaponPolicyController.IsKnife(inp.ActiveWeapon)
            && !PositioningV4WeaponPolicyController.IsGrenadeOrC4(inp.ActiveWeapon)
            && (CombatAdapter.IsPrimaryWeapon(inp.ActiveWeapon) || CombatAdapter.IsSecondaryWeapon(inp.ActiveWeapon));

        bool deployFinished = isAllowedFirearm && inp.NextPrimaryAttackTick <= inp.Tick && inp.AmmoOrSecondaryValid;

        // Atualizar contador de estabilidade consecutiva do handle
        if (deployFinished && !inp.CompetingWriterDetectedSinceConfirm)
        {
            if (inp.ActiveWeaponHandle != 0 && inp.ActiveWeaponHandle == tr.LastHandle)
            {
                tr.StabilityTicks++;
            }
            else
            {
                tr.LastHandle = inp.ActiveWeaponHandle;
                tr.StabilityTicks = 1;
            }
        }
        else
        {
            tr.StabilityTicks = 0;
            tr.LastHandle = inp.ActiveWeaponHandle;
        }

        bool primaryReadyConfirmed = deployFinished
            && !inp.CompetingWriterDetectedSinceConfirm
            && tr.StabilityTicks >= RequiredStabilityTicks;

        bool withinPredictivePrepWindow = !AllowKnifeDuringOpening || inp.RemainingMsToRisk <= PredictivePrepWindowMs;
        if (withinPredictivePrepWindow || inp.InsideRiskOrChoke || inp.Phase >= PositioningV4ExecutionPhase.STAGING_APPROACH)
        {
            tr.PrimaryPrepStarted = true;
        }

        // 1) Se arma primaria ja confirmada pronta:
        if (primaryReadyConfirmed)
        {
            tr.State = PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED;
            tr.SelectionAttempts = 0;

            // Em OPENING_TRANSIT longe da fronteira segura E antes de iniciar preparacao primaria, faca ainda e permitida
            if (!tr.PrimaryPrepStarted
                && inp.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT
                && inp.InsideSafeRegion && !inp.InsideRiskOrChoke
                && inp.RemainingMsToRisk > PredictivePrepWindowMs)
            {
                return new(PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED, AllowKnife: true,
                    ShouldEmitSwitchCommand: false, PrimaryReadyConfirmed: true, MustCancelFailClosed: false,
                    StabilityTicks: tr.StabilityTicks, SelectionAttempts: 0, Reason: "PRIMARY_READY_SAFE_OPENING");
            }

            return new(PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED, AllowKnife: false,
                ShouldEmitSwitchCommand: false, PrimaryReadyConfirmed: true, MustCancelFailClosed: false,
                StabilityTicks: tr.StabilityTicks, SelectionAttempts: 0, Reason: "PRIMARY_READY_CONFIRMED");
        }

        // 2) Se esta em OPENING_TRANSIT seguro, longe da janela preditiva (1650ms) e preparacao primaria nao iniciou: faca segura permitida
        if (!tr.PrimaryPrepStarted
            && inp.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT
            && inp.InsideSafeRegion && !inp.InsideRiskOrChoke
            && inp.RemainingMsToRisk > PredictivePrepWindowMs)
        {
            tr.State = PositioningV4WeaponPolicyController.IsKnife(inp.ActiveWeapon)
                ? PositioningV4WeaponReadinessState.KNIFE_ACTIVE_SAFE
                : PositioningV4WeaponReadinessState.PRIMARY_DEPLOYING;
            tr.SelectionAttempts = 0;
            return new(tr.State, AllowKnife: true, ShouldEmitSwitchCommand: false,
                PrimaryReadyConfirmed: false, MustCancelFailClosed: false,
                StabilityTicks: tr.StabilityTicks, SelectionAttempts: 0, Reason: "KNIFE_ACTIVE_SAFE");
        }

        // 3) Se ja e arma de fogo permitida, mas ainda esta terminando deploy ou completando stability ticks:
        if (isAllowedFirearm && inp.AmmoOrSecondaryValid)
        {
            tr.State = PositioningV4WeaponReadinessState.PRIMARY_DEPLOYING;
            return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: false,
                PrimaryReadyConfirmed: false, MustCancelFailClosed: false,
                StabilityTicks: tr.StabilityTicks, SelectionAttempts: tr.SelectionAttempts,
                Reason: deployFinished ? "CONFIRMING_HANDLE_STABILITY" : "PRIMARY_DEPLOYING_WAIT_NEXT_ATTACK");
        }

        // 4) Nao e arma de fogo (e faca/granada/C4) perto ou dentro da fronteira de risco:
        if (inp.InsideRiskOrChoke || inp.Phase >= PositioningV4ExecutionPhase.STAGING_APPROACH)
        {
            // Se um writer externo/nativo conseguiu trocar para granada/faca dentro de zona de risco,
            // tenta 1 unica correcao imediata se ainda dentro do limite e fora de choke; se ja em choke ou esgotou tentativas -> fail-closed!
            if (inp.InsideRiskOrChoke && PositioningV4WeaponPolicyController.IsKnife(inp.ActiveWeapon))
            {
                tr.State = PositioningV4WeaponReadinessState.WEAPON_SWITCH_FAILED;
                return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: true,
                    PrimaryReadyConfirmed: false, MustCancelFailClosed: true,
                    StabilityTicks: 0, SelectionAttempts: tr.SelectionAttempts, Reason: "KNIFE_IN_RISK_OR_CHOKE_FAIL_CLOSED");
            }
        }

        // Emitir comando unico throttled (>= 250ms).
        // Em OPENING_TRANSIT seguro (longe da risk boundary > 1650ms) sob PRIMARY_FROM_FREEZE_END,
        // re-afirma arma primaria contra CCSBot nativo sem queimar o limite de 2 tentativas da risk boundary!
        bool inSafeOpeningFarFromRisk = !AllowKnifeDuringOpening
            && inp.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT
            && inp.InsideSafeRegion && !inp.InsideRiskOrChoke
            && inp.RemainingMsToRisk > PredictivePrepWindowMs;

        bool throttleOk = (inp.Tick - tr.LastSwitchCmdTick) >= CommandThrottleTicks;
        if (throttleOk)
        {
            if (!inSafeOpeningFarFromRisk && tr.SelectionAttempts >= MaxSelectionAttempts)
            {
                tr.State = PositioningV4WeaponReadinessState.WEAPON_SWITCH_FAILED;
                return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: false,
                    PrimaryReadyConfirmed: false, MustCancelFailClosed: true,
                    StabilityTicks: 0, SelectionAttempts: tr.SelectionAttempts, Reason: "WEAPON_SWITCH_FAILED_MAX_ATTEMPTS");
            }
            if (!inSafeOpeningFarFromRisk)
            {
                tr.SelectionAttempts++;
            }
            tr.LastSwitchCmdTick = inp.Tick;
            tr.State = PositioningV4WeaponReadinessState.PRIMARY_SWITCH_REQUESTED;
            return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: true,
                PrimaryReadyConfirmed: false, MustCancelFailClosed: false,
                StabilityTicks: 0, SelectionAttempts: tr.SelectionAttempts,
                Reason: inSafeOpeningFarFromRisk ? "PRIMARY_REASSERT_SAFE_OPENING" : $"PRIMARY_SWITCH_REQUESTED_ATTEMPT_{tr.SelectionAttempts}");
        }

        tr.State = PositioningV4WeaponReadinessState.PRIMARY_SWITCH_REQUESTED;
        return new(tr.State, AllowKnife: false, ShouldEmitSwitchCommand: false,
            PrimaryReadyConfirmed: false, MustCancelFailClosed: false,
            StabilityTicks: 0, SelectionAttempts: tr.SelectionAttempts, Reason: "PRIMARY_SWITCH_THROTTLE_WAIT");
    }
}
