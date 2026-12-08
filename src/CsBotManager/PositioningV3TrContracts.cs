using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

// =====================================================================================
// MARCO 2B.10.18 - PRE-FLIGHT TR_SINGLE
// Contratos declarativos (Shadow-only) para o primeiro Canary TR_SINGLE.
//
// REGRAS INVIOLAVEIS:
//  - Nenhuma autoridade TR e concedida nesta macrofase.
//  - AuthorityEnabled e sempre false (constante, nao configuravel por ambiente).
//  - Nenhum lease de posicionamento/movimento e emitido aqui.
//  - Nenhum destino Utility e sobrescrito aqui.
//  - Todo gate e FAIL-CLOSED: contexto desconhecido => zero candidato.
// =====================================================================================

/// <summary>Vocabulario minimo de papel ofensivo TR exigido pela FASE D.</summary>
public enum TrOffensiveRole
{
    UNKNOWN,
    ENTRY,
    SECOND_ENTRY,
    SUPPORT,
    LURK,
    BOMB_CARRIER,
}

/// <summary>Estado causal da C4 observado no instante do snapshot pre-grant.</summary>
public enum TrBombState
{
    UNKNOWN,
    CARRIED_BY_CANDIDATE,
    CARRIED_BY_TEAMMATE,
    DROPPED,
    PLANTED,
}

public static class TrCausalStateNames
{
    public static readonly string[] AllowedForTrSingle = { "TRANSIT", "CLEARANCE", "STAGING", "HOLD" };
    public static readonly string[] BlockedForTrSingle = { "OBJECTIVE", "RETAKE", "SAVE" };

    public static bool IsAllowed(string? decodedStateName) =>
        !string.IsNullOrWhiteSpace(decodedStateName) &&
        AllowedForTrSingle.Contains(decodedStateName.Trim().ToUpperInvariant(), StringComparer.Ordinal);

    public static bool IsExplicitlyBlocked(string? decodedStateName) =>
        !string.IsNullOrWhiteSpace(decodedStateName) &&
        BlockedForTrSingle.Contains(decodedStateName.Trim().ToUpperInvariant(), StringComparer.Ordinal);
}

// -------------------------------------------------------------------------------------
// FASE C - snapshot causal pre-grant de C4 / objetivo
// -------------------------------------------------------------------------------------
public sealed record TrObjectiveContextSnapshot
{
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int SnapshotTick { get; init; }
    public int CandidateSlot { get; init; }

    /// <summary>Slot do carregador de C4 observado; -1 quando nenhum bot TR carrega.</summary>
    public int C4CarrierSlot { get; init; } = -1;
    /// <summary>false quando a varredura de carregadores nao pode ser concluida.</summary>
    public bool CarrierIdentityKnown { get; init; }
    public bool IsCandidateCarrier { get; init; }

    public TrBombState BombState { get; init; } = TrBombState.UNKNOWN;
    public bool BombPositionKnown { get; init; }
    public float BombPosX { get; init; }
    public float BombPosY { get; init; }
    public float BombPosZ { get; init; }

    public bool PlantIntent { get; init; }
    /// <summary>Bombsite alvo materializado pelo Utility AI ("A" / "B" / "NONE").</summary>
    public string TargetBombsite { get; init; } = "NONE";
    public bool TargetBombsiteKnown { get; init; }
    /// <summary>Revision do BombObjectiveState (Guid do Utility).</summary>
    public string BombRevision { get; init; } = string.Empty;
    /// <summary>Slot do bot que o Utility AI designou como dono do objetivo; -1 quando nenhum.</summary>
    public int ObjectiveAuthorityOwnerSlot { get; init; } = -1;

    public string[] UnknownFields { get; init; } = Array.Empty<string>();

    public bool ObjectiveContextComplete =>
        CarrierIdentityKnown
        && BombState != TrBombState.UNKNOWN
        && !string.IsNullOrWhiteSpace(BombRevision)
        && TargetBombsiteKnown
        && UnknownFields.Length == 0;
}

public sealed record TrObjectiveContextDecision
{
    public bool Blocked { get; init; }
    public string PrimaryTag { get; init; } = string.Empty;
    public string[] FailedRequirements { get; init; } = Array.Empty<string>();
    public TrBombState BombState { get; init; } = TrBombState.UNKNOWN;
    public bool FailClosed => Blocked;
}

/// <summary>
/// FASE C - gate fail-closed de C4/objetivo. Qualquer campo obrigatorio desconhecido
/// produz <c>TR_OBJECTIVE_CONTEXT_UNKNOWN</c> e zero candidato.
/// </summary>
public static class PositioningV3TrObjectiveContextGate
{
    public const string UnknownTag = "TR_OBJECTIVE_CONTEXT_UNKNOWN";

    public static TrObjectiveContextDecision Evaluate(TrObjectiveContextSnapshot? snap)
    {
        if (snap == null)
        {
            return new TrObjectiveContextDecision
            {
                Blocked = true,
                PrimaryTag = UnknownTag,
                FailedRequirements = new[] { UnknownTag },
                BombState = TrBombState.UNKNOWN,
            };
        }

        var fails = new List<string>();

        if (snap.UnknownFields.Length > 0)
        {
            foreach (var f in snap.UnknownFields)
            {
                if (!string.IsNullOrWhiteSpace(f)) fails.Add($"{UnknownTag}:{f}");
            }
        }
        if (!snap.CarrierIdentityKnown) fails.Add($"{UnknownTag}:C4CarrierSlot");
        if (snap.BombState == TrBombState.UNKNOWN) fails.Add($"{UnknownTag}:BombState");
        if (!snap.TargetBombsiteKnown) fails.Add($"{UnknownTag}:TargetBombsite");
        if (string.IsNullOrWhiteSpace(snap.BombRevision)) fails.Add($"{UnknownTag}:BombRevision");

        // Bloqueios objetivos (independente de completude)
        if (snap.IsCandidateCarrier) fails.Add("TR_CANDIDATE_CARRIES_C4");
        if (snap.BombState == TrBombState.CARRIED_BY_CANDIDATE) fails.Add("TR_CANDIDATE_CARRIES_C4");
        if (snap.BombState == TrBombState.DROPPED) fails.Add("TR_C4_DROPPED_OBJECTIVE_ACTIVE");
        if (snap.BombState == TrBombState.PLANTED) fails.Add("TR_OBJECTIVE_CONTEXT_ACTIVE");
        if (snap.PlantIntent) fails.Add("TR_PLANT_INTENT_ACTIVE");
        if (snap.ObjectiveAuthorityOwnerSlot >= 0 && snap.ObjectiveAuthorityOwnerSlot == snap.CandidateSlot)
            fails.Add("TR_OBJECTIVE_AUTHORITY_OWNED_BY_CANDIDATE");

        string primary = fails.Count == 0
            ? string.Empty
            : (fails.Any(f => f.StartsWith(UnknownTag, StringComparison.Ordinal)) ? UnknownTag : fails[0]);

        return new TrObjectiveContextDecision
        {
            Blocked = fails.Count > 0,
            PrimaryTag = primary,
            FailedRequirements = fails.Distinct(StringComparer.Ordinal).ToArray(),
            BombState = snap.BombState,
        };
    }
}

// -------------------------------------------------------------------------------------
// FASE D - papel ofensivo e formacao
// -------------------------------------------------------------------------------------
public sealed record TrRoleProjection
{
    public TrOffensiveRole Role { get; init; } = TrOffensiveRole.UNKNOWN;
    public bool Unambiguous { get; init; }
    public string Source { get; init; } = string.Empty;
    public string RuntimeRoleRaw { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
}

public static class PositioningV3TrRoleContract
{
    /// <summary>Somente SUPPORT e LURK sao autorizados para o primeiro TR_SINGLE.</summary>
    public static readonly TrOffensiveRole[] AllowedForFirstTrSingle =
    {
        TrOffensiveRole.SUPPORT,
        TrOffensiveRole.LURK,
    };

    /// <summary>Papeis explicitamente bloqueados no primeiro TR_SINGLE.</summary>
    public static readonly TrOffensiveRole[] BlockedForFirstTrSingle =
    {
        TrOffensiveRole.BOMB_CARRIER,
        TrOffensiveRole.ENTRY,
        TrOffensiveRole.SECOND_ENTRY,
        TrOffensiveRole.UNKNOWN,
    };

    public const string SourceCausal = "RoleManager.GetBotRole+C4Possession+PlanOrderFlags";

    /// <summary>
    /// Projecao causal do papel de Utility para o vocabulario do contrato TR.
    /// A Utility AI NAO expoe ENTRY/SECOND_ENTRY/SUPPORT/LURK nativamente; a projecao
    /// e declarada e SO RESTRINGE (nunca concede): qualquer ambiguidade => UNKNOWN.
    /// SECOND_ENTRY nunca e projetado (nao distinguivel) => sempre bloqueado.
    /// </summary>
    public static TrRoleProjection Project(
        string? runtimeRole,
        bool hasC4,
        bool orderWatchingFlank,
        bool orderIsNoiseGroup)
    {
        string raw = (runtimeRole ?? string.Empty).Trim();
        if (hasC4)
        {
            return new TrRoleProjection
            {
                Role = TrOffensiveRole.BOMB_CARRIER,
                Unambiguous = true,
                Source = SourceCausal,
                RuntimeRoleRaw = raw,
                Notes = "C4 possession is causal and overrides any Utility role.",
            };
        }

        string mapped = PositioningSpotSemanticContract.MapRuntimeRoleString(raw);
        return mapped switch
        {
            "ENTRY" => new TrRoleProjection
            {
                Role = TrOffensiveRole.ENTRY, Unambiguous = true, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "EntryFragger runtime role.",
            },
            "LURKER" => new TrRoleProjection
            {
                Role = TrOffensiveRole.LURK, Unambiguous = true, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "Lurker runtime role.",
            },
            "SUPPORT" => new TrRoleProjection
            {
                Role = TrOffensiveRole.SUPPORT, Unambiguous = true, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "Support runtime role.",
            },
            "ROTATOR" => (orderWatchingFlank || orderIsNoiseGroup)
                ? new TrRoleProjection
                {
                    Role = TrOffensiveRole.LURK, Unambiguous = true, Source = SourceCausal,
                    RuntimeRoleRaw = raw, Notes = "Rotator with flank/noise order projects to LURK.",
                }
                : new TrRoleProjection
                {
                    Role = TrOffensiveRole.SUPPORT, Unambiguous = true, Source = SourceCausal,
                    RuntimeRoleRaw = raw, Notes = "Rotator without flank/noise order projects to SUPPORT.",
                },
            "ANCHOR" => new TrRoleProjection
            {
                Role = TrOffensiveRole.SUPPORT, Unambiguous = true, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "Anchor projects to non-entry SUPPORT.",
            },
            "AWPER" => new TrRoleProjection
            {
                Role = TrOffensiveRole.SUPPORT, Unambiguous = true, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "AWPer projects to non-entry SUPPORT.",
            },
            _ => new TrRoleProjection
            {
                Role = TrOffensiveRole.UNKNOWN, Unambiguous = false, Source = SourceCausal,
                RuntimeRoleRaw = raw, Notes = "Runtime role absent or not mappable.",
            },
        };
    }

    public static bool IsAuthorized(TrOffensiveRole role) =>
        AllowedForFirstTrSingle.Contains(role);

    public static string ToSemanticContractRoleString(TrOffensiveRole role) => role switch
    {
        TrOffensiveRole.BOMB_CARRIER => "BOMB_CARRIER",
        TrOffensiveRole.ENTRY => "ENTRY",
        TrOffensiveRole.SECOND_ENTRY => "ENTRY",
        TrOffensiveRole.SUPPORT => "SUPPORT",
        TrOffensiveRole.LURK => "LURKER",
        _ => "UNKNOWN",
    };

    public static bool TryEvaluateTrSpotRoleCompatibility(
        string? spotId,
        TrOffensiveRole projectedRole,
        out bool roleCompatible)
    {
        roleCompatible = false;
        if (!PositioningSpotSemanticContract.TryGetAllowedRoles(spotId, out var allowed))
            return false;
        if (allowed.Length == 0)
        {
            roleCompatible = true;
            return true;
        }
        string mapped = ToSemanticContractRoleString(projectedRole);
        if (mapped == "UNKNOWN")
        {
            roleCompatible = false;
            return true;
        }
        roleCompatible = allowed.Contains(mapped, StringComparer.OrdinalIgnoreCase);
        return true;
    }
}

public enum TrRoleAbsenceClassification
{
    ROLE_NOT_PRESENT_IN_MATCH,
    ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE,
    ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE,
    ROLE_PRESENT_BUT_C4_BLOCKED,
    ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED,
    ROLE_PROJECTION_DEFECT,
    UNKNOWN,
}

public static class PositioningV3TrRoleAuditClassifier
{
    public static TrRoleAbsenceClassification ClassifyRow(
        bool roleProjectedUnambiguous,
        bool hasSelectedTop5Candidate,
        string? top5RejectionReason,
        bool routeCertified,
        bool entryCertified,
        bool c4ContextBlocked,
        bool safeRedirectSafe)
    {
        if (!roleProjectedUnambiguous)
        {
            return TrRoleAbsenceClassification.ROLE_PROJECTION_DEFECT;
        }

        string top5Reason = top5RejectionReason ?? string.Empty;
        if (!hasSelectedTop5Candidate)
        {
            if (top5Reason.Contains("ROLE_INCOMPATIBLE", StringComparison.OrdinalIgnoreCase))
            {
                return TrRoleAbsenceClassification.ROLE_PROJECTION_DEFECT;
            }
            if (top5Reason.Contains("ROUTE_NOT_CERTIFIED", StringComparison.OrdinalIgnoreCase))
            {
                return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE;
            }
            return TrRoleAbsenceClassification.ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE;
        }

        if (c4ContextBlocked)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_C4_BLOCKED;
        }
        if (!routeCertified || !entryCertified)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE;
        }
        if (!safeRedirectSafe)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED;
        }
        return TrRoleAbsenceClassification.ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE;
    }

    public static TrRoleAbsenceClassification ClassifyRoleAbsence(
        int rowsWithRole,
        int rowsWithRoleProjectionDefect,
        int rowsWithTop5Candidate,
        int rowsWithRouteCertified,
        int rowsBlockedByC4,
        int rowsBlockedBySafeRedirect)
    {
        if (rowsWithRole <= 0)
        {
            return TrRoleAbsenceClassification.ROLE_NOT_PRESENT_IN_MATCH;
        }
        if (rowsWithTop5Candidate == 0)
        {
            if (rowsWithRoleProjectionDefect > 0)
            {
                return TrRoleAbsenceClassification.ROLE_PROJECTION_DEFECT;
            }
            return TrRoleAbsenceClassification.ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE;
        }
        if (rowsWithRoleProjectionDefect >= rowsWithRole - rowsWithTop5Candidate && rowsWithRoleProjectionDefect > 0 && rowsWithRouteCertified == 0)
        {
            return TrRoleAbsenceClassification.ROLE_PROJECTION_DEFECT;
        }
        if (rowsWithRouteCertified == 0)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE;
        }
        if (rowsBlockedByC4 > 0 && rowsBlockedByC4 >= rowsBlockedBySafeRedirect)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_C4_BLOCKED;
        }
        if (rowsBlockedBySafeRedirect > 0)
        {
            return TrRoleAbsenceClassification.ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED;
        }
        return TrRoleAbsenceClassification.ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE;
    }
}

// -------------------------------------------------------------------------------------
// FASE F - safe redirect ofensivo
// -------------------------------------------------------------------------------------
public enum TrSafeRedirectStatus
{
    TR_OPENING_ACTIVE_AND_SAFE,
    TR_OPENING_ACTIVE_BUT_UNSAFE,
    TR_OPENING_ALREADY_COMPLETED,
    TR_OPENING_MISSING,
    TR_OBJECTIVE_CONTEXT_ACTIVE,
    TR_CONTEXT_UNKNOWN,
}

public enum TrOpeningContext
{
    Missing,
    Active,
    Completed,
    Unknown,
}

public sealed record TrSafeRedirectInput
{
    public TrOpeningContext OpeningContext { get; init; } = TrOpeningContext.Missing;
    public bool DynamicContextKnown { get; init; }
    public bool ObjectiveContextKnown { get; init; }
    public bool ObjectiveContextActive { get; init; }

    /// <summary>Freeze time: bots nao podem se deslocar; nenhum redirect e seguro.</summary>
    public bool RoundFrozen { get; init; }
    /// <summary>Round encerrado / bomba plantada: janela ofensiva inexistente.</summary>
    public bool RoundEnded { get; init; }
    /// <summary>Tempo restante insuficiente para completar a rota antes do fim da janela ofensiva.</summary>
    public bool OpeningWindowExpired { get; init; }

    public bool CoordinatedEntryActive { get; init; }
    public bool CriticalPortalActive { get; init; }
    public bool QueueHold { get; init; }
    public bool StepTransition { get; init; }
    public bool RecoveryActive { get; init; }
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool BombContextChangedRecently { get; init; }
    public bool BombsiteCommitmentStable { get; init; } = true;
    public bool TradeSpacingCritical { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
}

public sealed record TrSafeRedirectEvaluation
{
    public TrSafeRedirectStatus Status { get; init; } = TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN;
    public bool SafeToRedirect { get; init; }
    public bool CountsForRedirectGate => Status == TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE;
    public string[] BlockingReasons { get; init; } = Array.Empty<string>();
}

public static class PositioningV3TrSafeRedirectEvaluator
{
    public static TrSafeRedirectEvaluation Evaluate(TrSafeRedirectInput? s)
    {
        if (s == null || !s.DynamicContextKnown)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_CONTEXT_UNKNOWN" },
            };
        }
        if (!s.ObjectiveContextKnown)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_OBJECTIVE_CONTEXT_UNKNOWN" },
            };
        }
        if (s.ObjectiveContextActive)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_OBJECTIVE_CONTEXT_ACTIVE,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_OBJECTIVE_CONTEXT_ACTIVE" },
            };
        }
        if (s.OpeningContext == TrOpeningContext.Missing)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_OPENING_MISSING,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_OPENING_MISSING" },
            };
        }
        if (s.OpeningContext == TrOpeningContext.Unknown)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_OPENING_CONTEXT_UNKNOWN" },
            };
        }
        if (s.OpeningContext == TrOpeningContext.Completed)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_OPENING_ALREADY_COMPLETED,
                SafeToRedirect = false,
                BlockingReasons = new[] { "TR_OPENING_ALREADY_COMPLETED" },
            };
        }

        var blocks = new List<string>();
        if (s.RoundFrozen) blocks.Add("ROUND_FROZEN");
        if (s.RoundEnded) blocks.Add("ROUND_ENDED");
        if (s.OpeningWindowExpired) blocks.Add("OPENING_WINDOW_EXPIRED");
        if (s.CoordinatedEntryActive) blocks.Add("COORDINATED_ENTRY_ACTIVE");
        if (s.CriticalPortalActive) blocks.Add("CRITICAL_PORTAL_ACTIVE");
        if (s.QueueHold) blocks.Add("QUEUE_HOLD");
        if (s.StepTransition) blocks.Add("STEP_TRANSITION");
        if (s.RecoveryActive) blocks.Add("RECOVERY_ACTIVE");
        if (s.HasContact) blocks.Add("CONTACT_ACTIVE");
        if (s.TookDamage) blocks.Add("TOOK_DAMAGE");
        if (s.HostileUtility) blocks.Add("HOSTILE_UTILITY");
        if (s.InCombat) blocks.Add("IN_COMBAT");
        if (s.PlanChangedRecently) blocks.Add("PLAN_CHANGED_RECENTLY");
        if (s.RoleChangedRecently) blocks.Add("ROLE_CHANGED_RECENTLY");
        if (s.BombContextChangedRecently) blocks.Add("BOMB_CONTEXT_CHANGED_RECENTLY");
        if (!s.BombsiteCommitmentStable) blocks.Add("BOMBSITE_COMMITMENT_UNSTABLE");
        if (s.TradeSpacingCritical) blocks.Add("TRADE_SPACING_CRITICAL");
        if (s.SafeRedirectPointPassed) blocks.Add("SAFE_REDIRECT_POINT_PASSED");
        if (!s.RouteCertified) blocks.Add("ROUTE_NOT_CERTIFIED");
        if (!s.SpotReachable) blocks.Add("SPOT_UNREACHABLE");

        if (blocks.Count > 0)
        {
            return new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_OPENING_ACTIVE_BUT_UNSAFE,
                SafeToRedirect = false,
                BlockingReasons = blocks.ToArray(),
            };
        }

        return new TrSafeRedirectEvaluation
        {
            Status = TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE,
            SafeToRedirect = true,
            BlockingReasons = Array.Empty<string>(),
        };
    }
}

// -------------------------------------------------------------------------------------
// FASE G - distribuicao ofensiva TR
// -------------------------------------------------------------------------------------
public sealed record TrTeammateState
{
    public int Slot { get; init; }
    public string Sector { get; init; } = "UNKNOWN";
    public TrOffensiveRole Role { get; init; } = TrOffensiveRole.UNKNOWN;
    public bool HasC4 { get; init; }
    public string TargetSpotId { get; init; } = string.Empty;
    public float DistanceToCandidateSpot { get; init; } = -1f;
    public bool ExecutingToTargetSpot { get; init; } = false;
}

public sealed record TrDistributionInput
{
    public int CandidateSlot { get; init; }
    public string CandidateSpotId { get; init; } = string.Empty;
    public string CandidateSector { get; init; } = "UNKNOWN";
    public TrOffensiveRole CandidateRole { get; init; } = TrOffensiveRole.UNKNOWN;
    public string CommittedBombsite { get; init; } = "NONE";
    public IReadOnlyList<TrTeammateState> Teammates { get; init; } = Array.Empty<TrTeammateState>();
    public IReadOnlyList<string> ReservedSpotIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> CriticalEntrySpotIds { get; init; } = Array.Empty<string>();
}

public sealed record TrDistributionDecision
{
    public bool Approved { get; init; }
    public string[] Rejections { get; init; } = Array.Empty<string>();
    public int AliveTrCount { get; init; }
    public int CandidateSectorCount { get; init; }
    public int LurkerCount { get; init; }
    public int SupportCount { get; init; }
}

/// <summary>
/// FASE G - TRTeamDistributionGate. Parametros de classificacao Shadow (nao sao gates de runtime
/// nem thresholds neurais): concentracao, abandono de bombsite, lurker duplicado, suporte ausente,
/// conflito com carrier, reserva conflitante e rota cruzando entry path critico.
/// </summary>
public static class PositioningV3TrTeamDistributionGate
{
    public const int MaxSameNonMidSector = 3;
    public const int MinAliveForSupportRequirement = 3;
    public const float CarrierCausalConflictRadiusUnits = 180.0f;

    public static TrDistributionDecision Evaluate(TrDistributionInput? input)
    {
        if (input == null)
        {
            return new TrDistributionDecision
            {
                Approved = false,
                Rejections = new[] { "DISTRIBUTION_INPUT_MISSING" },
            };
        }

        var mates = input.Teammates ?? Array.Empty<TrTeammateState>();
        var rejections = new List<string>();

        int alive = mates.Count(m => m.Slot != input.CandidateSlot) + 1;
        string candSector = string.IsNullOrWhiteSpace(input.CandidateSector) ? "UNKNOWN" : input.CandidateSector;
        int sameSector = mates.Count(m => m.Slot != input.CandidateSlot && Same(m.Sector, candSector)) + 1;

        int lurkers = mates.Count(m => m.Slot != input.CandidateSlot && m.Role == TrOffensiveRole.LURK)
                      + (input.CandidateRole == TrOffensiveRole.LURK ? 1 : 0);
        int supports = mates.Count(m => m.Slot != input.CandidateSlot && m.Role == TrOffensiveRole.SUPPORT)
                       + (input.CandidateRole == TrOffensiveRole.SUPPORT ? 1 : 0);

        if (!Same(candSector, "MID") && sameSector >= MaxSameNonMidSector)
            rejections.Add($"EXCESSIVE_CONCENTRATION:{candSector}:{sameSector}");

        string committed = (input.CommittedBombsite ?? "NONE").Trim().ToUpperInvariant();
        if (committed is "A" or "B")
        {
            int committedCount = mates.Count(m => m.Slot != input.CandidateSlot && Same(m.Sector, committed))
                                 + (Same(candSector, committed) || Same(candSector, "MID") ? 1 : 0);
            if (committedCount == 0) rejections.Add($"BOMBSITE_ABANDONED:{committed}");
        }

        if (lurkers > 1) rejections.Add($"DUPLICATE_LURKER:{lurkers}");

        if (alive >= MinAliveForSupportRequirement && supports == 0)
            rejections.Add("SUPPORT_ABSENT");

        var carrier = mates.FirstOrDefault(m => m.HasC4);
        if (carrier != null)
        {
            bool withinCausalRadius = carrier.DistanceToCandidateSpot >= 0f
                                      && carrier.DistanceToCandidateSpot <= CarrierCausalConflictRadiusUnits;
            bool executingToCandidate = carrier.ExecutingToTargetSpot
                                        && !string.IsNullOrWhiteSpace(carrier.TargetSpotId)
                                        && Same(carrier.TargetSpotId, input.CandidateSpotId);
            bool unknownDistanceFallback = carrier.DistanceToCandidateSpot < 0f
                                           && !string.IsNullOrWhiteSpace(carrier.TargetSpotId)
                                           && Same(carrier.TargetSpotId, input.CandidateSpotId);
            if (withinCausalRadius || executingToCandidate || unknownDistanceFallback)
                rejections.Add($"CARRIER_SPOT_CONFLICT:{carrier.Slot}");
        }

        foreach (var reserved in input.ReservedSpotIds ?? Array.Empty<string>())
        {
            if (Same(reserved, input.CandidateSpotId))
            {
                rejections.Add($"RESERVATION_CONFLICT:{reserved}");
                break;
            }
        }

        foreach (var entrySpot in input.CriticalEntrySpotIds ?? Array.Empty<string>())
        {
            if (Same(entrySpot, input.CandidateSpotId))
            {
                rejections.Add($"ROUTE_CROSSES_CRITICAL_ENTRY_PATH:{entrySpot}");
                break;
            }
        }

        return new TrDistributionDecision
        {
            Approved = rejections.Count == 0,
            Rejections = rejections.Distinct(StringComparer.Ordinal).ToArray(),
            AliveTrCount = alive,
            CandidateSectorCount = sameSector,
            LurkerCount = lurkers,
            SupportCount = supports,
        };
    }

    private static bool Same(string? a, string? b) =>
        string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
}

// -------------------------------------------------------------------------------------
// FASE B - contrato TR_SINGLE (Shadow-only)
// -------------------------------------------------------------------------------------
public sealed record TrSingleCandidateInput
{
    public string Team { get; init; } = "TR";
    public int ActiveNeuralLeasesInRound { get; init; }
    public string DecodedStateName { get; init; } = "STAGING";

    public AllowedSectorResolution SectorResolution { get; init; } = new();
    public RestrictedRankingResult RestrictedRanking { get; init; } = new();
    public bool CandidateFromFilteredTopFive { get; init; }

    public TrRoleProjection Role { get; init; } = new();
    public bool RoleCompatible { get; init; }
    public bool UtilitySectorKnown { get; init; }

    public TrObjectiveContextSnapshot? ObjectiveContext { get; init; }
    public string BombRevisionAtEvaluation { get; init; } = string.Empty;
    public string BombRevisionAtHandoff { get; init; } = string.Empty;

    public bool IsBombPlanted { get; init; }
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }

    public bool SpotOccupied { get; init; }
    public bool RouteCertified { get; init; }
    public bool EntrySegmentCertified { get; init; }
    public bool SpotReachable { get; init; }
    public bool SpotAuthorizedForTr { get; init; }
    public bool InAuthoritativeCanaryMask { get; init; }

    public TrSafeRedirectEvaluation SafeRedirect { get; init; } = new();
    public bool ConfidenceAndStabilityPassed { get; init; }
    public float? StateConfidence { get; init; }
    public float? SectorConfidence { get; init; }
    public float? SpotConfidence { get; init; }
    public float? JointScoreMargin { get; init; }
    public int? StabilityCount { get; init; }
    public double? BudgetMarginMs { get; init; }
    public bool? RouteParity { get; init; }
    public bool AllCausalFieldsKnown { get; init; } = true;
    public TrAuthorityEligibilityEvaluation? PrecomputedCanonical { get; init; }
    public bool TeamDistributionApproved { get; init; }
    public bool ReservationAvailable { get; init; }
    public bool UtilityFallbackAvailable { get; init; } = true;
}

public sealed record TrSingleContractDecision
{
    /// <summary>Constante. Nunca true: CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED=false.</summary>
    public bool AuthorityEnabled => false;
    public bool WouldBeEligibleForTrSingle { get; init; }
    public string[] FailedRequirements { get; init; } = Array.Empty<string>();
    public string RoleName { get; init; } = nameof(TrOffensiveRole.UNKNOWN);
    public string ObjectiveContextTag { get; init; } = string.Empty;
    public TrAuthorityEligibilityEvaluation CanonicalEvaluation { get; init; } = new();
}

public static class PositioningV3TrSingleAuthorityContract
{
    public const int MaxBotsPerRound = 1;
    public const string TrAuthorityEnvFlag = "CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED";
    public const string TrShadowEnvFlag = "CSBOT_POSITIONING_V3_TR_SHADOW";

    /// <summary>Kill switch estrutural: TR nunca recebe autoridade nesta macrofase.</summary>
    public static bool TrAuthorityRequestedByEnv()
    {
        string raw = (Environment.GetEnvironmentVariable(TrAuthorityEnvFlag) ?? "false").Trim();
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
               || raw == "1";
    }

    public static TrSingleContractDecision EvaluateShadowOnly(TrSingleCandidateInput? c)
    {
        if (c == null)
        {
            var nullEval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(null);
            return new TrSingleContractDecision
            {
                WouldBeEligibleForTrSingle = false,
                FailedRequirements = nullEval.AllRejectionReasons,
                CanonicalEvaluation = nullEval,
            };
        }

        // Quando chamador fornece métricas reais de predição, usa exatamente os valores observados;
        // apenas mocks legados (2B.10.18) que não populam os floats continuam expressando seu flag booleano.
        float stateConf = c.StateConfidence ?? (c.ConfidenceAndStabilityPassed ? PositioningV3TrCanonicalEligibility.MinStateConfidence : 0.0f);
        float secConf = c.SectorConfidence ?? (c.ConfidenceAndStabilityPassed ? PositioningV3TrCanonicalEligibility.MinSectorConfidence : 0.0f);
        float spotConf = c.SpotConfidence ?? (c.ConfidenceAndStabilityPassed ? PositioningV3TrCanonicalEligibility.MinSpotConfidence : 0.0f);
        float jointMargin = c.JointScoreMargin ?? (c.ConfidenceAndStabilityPassed ? PositioningV3TrCanonicalEligibility.MinJointMargin : 0.0f);
        int stability = c.StabilityCount ?? (c.ConfidenceAndStabilityPassed ? PositioningV3TrCanonicalEligibility.RequiredStabilityCycles : 0);
        double? budgetMargin = c.BudgetMarginMs ?? (c.RouteCertified ? 1000.0 : (double?)null);
        bool routeParity = c.RouteParity ?? (c.RouteCertified && c.EntrySegmentCertified);

        var canonical = c.PrecomputedCanonical ?? PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            new TrAuthorityEligibilityInput
            {
                Team = c.Team,
                ActiveNeuralLeasesInRound = c.ActiveNeuralLeasesInRound,
                MaxBotsPerRound = MaxBotsPerRound,
                InferenceSuccess = true,
                HasValidCandidate = true,
                DecodedStateName = c.DecodedStateName,
                StateConfidence = stateConf,
                SectorConfidence = secConf,
                SpotConfidence = spotConf,
                JointMargin = jointMargin,
                StabilityCount = stability,
                BotSlot = c.ObjectiveContext?.CandidateSlot ?? -1,
                ProjectedRole = c.Role.Role,
                RoleUnambiguous = c.Role.Unambiguous,
                RoleCompatible = c.RoleCompatible,
                UtilitySectorKnown = c.UtilitySectorKnown,
                SectorContextValid = c.SectorResolution.ContextValid,
                SectorRejectionReason = c.SectorResolution.RejectionReason,
                AllowedCanonicalSector = c.SectorResolution.AllowedCanonicalSector != CanonicalSector.Unknown
                    ? c.SectorResolution.AllowedCanonicalSector
                    : CanonicalSectorNormalizer.Normalize(c.SectorResolution.AllowedSector),
                HasRestrictedCandidate = c.RestrictedRanking.HasCandidate,
                CandidateFromFilteredTopFive = c.CandidateFromFilteredTopFive,
                SelectedSpotIndex = c.RestrictedRanking.SelectedSpotIndex,
                SelectedSpotId = c.RestrictedRanking.SelectedSpotId,
                SelectedSector = c.RestrictedRanking.SelectedSector,
                RestrictedRejectionReason = c.RestrictedRanking.RejectionReason,
                InAuthoritativeCanaryMask = c.InAuthoritativeCanaryMask,
                SpotAuthorizedForTr = c.SpotAuthorizedForTr,
                ObjectiveContext = c.ObjectiveContext,
                IsBombPlanted = c.IsBombPlanted,
                BombRevisionAtEvaluation = c.BombRevisionAtEvaluation,
                BombRevisionAtHandoff = c.BombRevisionAtHandoff,
                SpotOccupied = c.SpotOccupied,
                SpotReachable = c.SpotReachable,
                RouteCertified = c.RouteCertified,
                EntryCertified = c.EntrySegmentCertified,
                RouteParity = routeParity,
                SafeRedirect = c.SafeRedirect,
                HasContact = c.HasContact,
                TookDamage = c.TookDamage,
                HostileUtility = c.HostileUtility,
                InCombat = c.InCombat,
                PlanStable = !c.PlanChangedRecently,
                RoleStable = !c.RoleChangedRecently,
                TeamDistributionApproved = c.TeamDistributionApproved,
                ReservationAvailable = c.ReservationAvailable,
                ReservedByOther = false,
                BudgetMarginMs = budgetMargin,
                AllCausalFieldsKnown = c.AllCausalFieldsKnown,
                HasActiveMovementOwnerConflict = false,
                CanAcquireNeuralMovementLease = true,
                UtilityFallbackAvailable = c.UtilityFallbackAvailable,
            });

        var objective = PositioningV3TrObjectiveContextGate.Evaluate(c.ObjectiveContext);
        string[] shadowTags = ProjectLegacyShadowTags(canonical, c, objective);

        return new TrSingleContractDecision
        {
            WouldBeEligibleForTrSingle = canonical.Eligible,
            FailedRequirements = shadowTags,
            RoleName = c.Role.Role.ToString(),
            ObjectiveContextTag = objective.PrimaryTag,
            CanonicalEvaluation = canonical,
        };
    }

    private static string[] ProjectLegacyShadowTags(
        TrAuthorityEligibilityEvaluation canonical,
        TrSingleCandidateInput c,
        TrObjectiveContextDecision objective)
    {
        if (canonical.Eligible)
            return Array.Empty<string>();

        var tags = new List<string>(canonical.AllRejectionReasons);
        if (!string.Equals(c.Team, "TR", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(c.Team, "T", StringComparison.OrdinalIgnoreCase))
        {
            tags.Add("TEAM_NOT_TR");
        }
        if (!c.Role.Unambiguous) tags.Add("ROLE_CONTEXT_AMBIGUOUS");
        if (c.Role.Role == TrOffensiveRole.BOMB_CARRIER) tags.Add("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:BOMB_CARRIER");
        if (!c.RoleCompatible) tags.Add("ROLE_INCOMPATIBLE");
        if (!c.RestrictedRanking.HasCandidate) tags.Add("NO_RESTRICTED_CANDIDATE");
        if (!c.SpotAuthorizedForTr) tags.Add("SPOT_NOT_AUTHORIZED_FOR_TR");
        foreach (var f in objective.FailedRequirements) tags.Add(f);
        if (c.IsBombPlanted) tags.Add("TR_OBJECTIVE_CONTEXT_ACTIVE");
        if (!string.Equals(c.BombRevisionAtEvaluation, c.BombRevisionAtHandoff, StringComparison.Ordinal))
            tags.Add("BOMB_REVISION_CHANGED");
        if (c.SpotOccupied) tags.Add("SPOT_OCCUPIED");
        if (!c.RouteCertified) tags.Add("ROUTE_NOT_CERTIFIED");
        if (!c.EntrySegmentCertified) tags.Add("ENTRY_SEGMENT_NOT_CERTIFIED");
        if (!c.SpotReachable) tags.Add("SPOT_UNREACHABLE");
        if (!c.SafeRedirect.CountsForRedirectGate) tags.Add($"SAFE_REDIRECT_BLOCKED:{c.SafeRedirect.Status}");
        if (!canonical.StateConfidencePassed || !canonical.SectorConfidencePassed || !canonical.SpotConfidencePassed
            || !canonical.JointMarginPassed || !canonical.StabilityPassed)
        {
            tags.Add("CONFIDENCE_OR_STABILITY_FAILED");
        }
        if (c.PlanChangedRecently) tags.Add("PLAN_CHANGED_RECENTLY");
        if (c.RoleChangedRecently) tags.Add("ROLE_CHANGED_RECENTLY");
        if (!c.TeamDistributionApproved) tags.Add("TEAM_DISTRIBUTION_GATE_REJECTED");

        return tags.Distinct(StringComparer.Ordinal).ToArray();
    }

    // Guardas estruturais de Shadow: nenhum caminho de lease/grant/destino existe para TR.
    public static bool ShadowCanAcquireTrPositioningLease => false;
    public static bool ShadowCanAcquireTrMovementLease => false;
    public static bool ShadowCanChangeTrDestination => false;
}

// -------------------------------------------------------------------------------------
// FASE G - escopo de reserva TR (isolamento por time estrutural)
// -------------------------------------------------------------------------------------
/// <summary>
/// Escopo de reserva especifico de TR: instancia propria do registro, com time fixado.
/// O registro de CT nunca e compartilhado, o que torna o isolamento por time estrutural.
/// </summary>
public sealed class PositioningV3TrReservationScope
{
    public const string Team = "TR";
    private readonly PositioningV3NeuralSpotReservationRegistry _registry = new();

    public PositioningV3NeuralSpotReservationRegistry Registry => _registry;

    public int ActiveCount => _registry.ActiveCount;

    public bool TryReserve(long runtimeRoundInstanceId, int scoreRoundId, int botSlot, string spotId,
        int spotIndex, string sector, out NeuralSpotReservation created, out string failReason)
    {
        created = new NeuralSpotReservation();
        failReason = string.Empty;
        if (botSlot <= 0)
        {
            failReason = "INVALID_BOT_SLOT";
            return false;
        }
        var requested = new NeuralSpotReservation
        {
            ReservationId = $"tr_{runtimeRoundInstanceId}_{botSlot}_{spotId}",
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            ScoreRoundId = scoreRoundId,
            BotSlot = botSlot,
            SpotId = spotId,
            SpotIndex = spotIndex,
            Sector = sector,
            State = NeuralSpotReservationState.CREATED,
        };
        return _registry.TryCreate(requested, out created, out failReason);
    }

    public bool IsReservedByOther(long runtimeRoundInstanceId, string spotId, int botSlot) =>
        _registry.IsReservedByOther(runtimeRoundInstanceId, spotId, botSlot);

    public bool Release(long runtimeRoundInstanceId, string spotId, int ownerSlot, long tick, string reason) =>
        _registry.Release(runtimeRoundInstanceId, spotId, ownerSlot, tick, reason, out _, out _);

    public int ClearRound(long runtimeRoundInstanceId) => _registry.ReleaseAllForRound(runtimeRoundInstanceId, 0, "ROUND_END");
}
