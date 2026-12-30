using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager.Utility;

public sealed record UtilityCandidateContext(
    int Slot,
    string BotName,
    CsTeam Team,
    bool IsAlive,
    bool IsEnemyVisible,
    bool IsTeamControlled,
    bool HasRequiredUtilityInInventory,
    bool IsC4Carrier,
    bool HasActiveUtilityTask,
    bool WeaponWriterAuthorized,
    bool IsObjectiveOrLeaseLocked,
    string ObjectiveLockReason,
    float OriginX,
    float OriginY,
    float OriginZ,
    float VelX,
    float VelY,
    float VelZ,
    string AssignedSite,
    bool IsAnchorRole,
    bool IsEntryRole,
    bool HasSameSiteSubstitute);

public sealed record UtilityPlayContext(
    string UtilityKind,
    int WeaponDefIndex,
    string? LineupId,
    string TargetSectorId,
    ResolvedSite TargetSite,
    float StandX,
    float StandY,
    float StandZ,
    float PlayDeadlineSeconds,
    float RoundTimeRemaining,
    bool IsRetakeOnPlantedSite,
    bool AllowCrossSitePull,
    bool IsSectorAlreadyCovered,
    bool IsLineupOnCooldown,
    bool HasValidGeometricTarget,
    bool FlashSafetyApproved,
    string FlashSafetyReason,
    StandSpotSafetyResult? StandSpotSafety = null);

public sealed record UtilityViabilityResult(
    bool IsViable,
    string ReasonCode,
    string Detail,
    float? NavigableDistanceUnits,
    float? EstimatedEtaSeconds,
    float PriorityScore,
    bool UsedNavMeshDistance);

/// <summary>
/// Avaliador determinístico de viabilidade pré-reserva para tarefas de utilitárias (Frente 1).
/// Não usa limite fixo universal de 1150u: decide por ETA real na rota navegável, prazo da jogada,
/// inventário real (46/48 por lado), papel, proteção de âncora do site oposto, combate, objetivo e substituto.
/// </summary>
public static class UtilityViabilityEvaluator
{
    public const float EffectiveTransitSpeedUnitsPerSec = 215.0f;
    public const float StabilizationAndEquipOverheadSec = 2.8f;
    public const float MinRoundBufferAfterThrowSec = 6.0f;

    public static UtilityViabilityResult Evaluate(
        UtilityCandidateContext candidate,
        UtilityPlayContext play,
        Func<float, float, float, float, float, float, float?>? navDistanceProvider = null)
    {
        if (!candidate.IsAlive)
            return Deny("PHYSICAL_STATE_INVALID", "BotInvalidOrDead");

        if (!candidate.IsTeamControlled)
            return Deny("OBJECTIVE_LOCK", "TeamNotControlledByCsBot");

        if (candidate.IsEnemyVisible)
            return Deny("COMBAT_INTERRUPTION", "EnemyVisibleBeforeTask");

        if (!candidate.WeaponWriterAuthorized)
            return Deny("OBJECTIVE_LOCK", "V4WeaponWriterBlocked");

        if (candidate.IsObjectiveOrLeaseLocked)
            return Deny("OBJECTIVE_LOCK", string.IsNullOrEmpty(candidate.ObjectiveLockReason) ? "ObjectiveOrLeaseLocked" : candidate.ObjectiveLockReason);

        if (candidate.Team == CsTeam.Terrorist && candidate.IsC4Carrier)
            return Deny("OBJECTIVE_LOCK", "BombCarrierProtected");

        if (!candidate.HasRequiredUtilityInInventory)
            return Deny("INVENTORY_MISSING", $"UtilityMissingFromInventory(def={play.WeaponDefIndex})");

        if (candidate.HasActiveUtilityTask)
            return Deny("REPLAY_PRECONDITION", "SlotThrowAlreadyActive");

        if (play.IsLineupOnCooldown)
            return Deny("COOLDOWN_ACTIVE", "LineupCooldownActive");

        if (play.IsSectorAlreadyCovered)
            return Deny("SECTOR_ALREADY_COVERED", "SectorAlreadyCovered");

        if (play.StandSpotSafety is { Approved: false } unsafeStand)
            return Deny(unsafeStand.ReasonCode, unsafeStand.Detail);

        string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(play.UtilityKind);
        if (normKind == "flashbang")
        {
            if (!play.HasValidGeometricTarget)
                return Deny("FLASH_MISSING_GEOMETRIC_TARGET", "FlashMissingGeometricTarget");
            if (!play.FlashSafetyApproved)
                return Deny(string.IsNullOrEmpty(play.FlashSafetyReason) ? "FLASH_ALLY_EXPOSED_PREVENTED" : play.FlashSafetyReason,
                    $"FlashSafetyRejected:{play.FlashSafetyReason}");
        }

        // Proteção de âncora do bombsite oposto quando há responsabilidade defensiva e não é retake no site plantado
        ResolvedSite botSite = MapSiteResolver.ResolveSiteCodeOnly(candidate.AssignedSite);
        bool isOppositeSite =
            play.TargetSite is ResolvedSite.A or ResolvedSite.B &&
            botSite is ResolvedSite.A or ResolvedSite.B &&
            botSite != play.TargetSite;

        if (isOppositeSite && !play.IsRetakeOnPlantedSite && !play.AllowCrossSitePull)
        {
            if (candidate.IsAnchorRole)
                return Deny("OPPOSITE_SITE_ANCHOR_PROTECTED", $"AnchorOf{botSite}CannotLeaveFor{play.TargetSite}");
            if (candidate.HasSameSiteSubstitute)
                return Deny("OPPOSITE_SITE_SUBSTITUTE_EXISTS", $"SubstituteAvailableOn{play.TargetSite}");
            if (candidate.Team == CsTeam.CounterTerrorist)
                return Deny("OPPOSITE_SITE_DEFENDER_PROTECTED", $"CtDefenderOf{botSite}CannotLeaveFor{play.TargetSite}");
        }

        // ETA real pela rota navegável (sem teto universal fixo de distância)
        float dx = play.StandX - candidate.OriginX;
        float dy = play.StandY - candidate.OriginY;
        float dz = play.StandZ - candidate.OriginZ;
        float euclid2D = MathF.Sqrt(dx * dx + dy * dy);

        bool usedNav = false;
        float? navDist = null;
        if (navDistanceProvider != null)
        {
            usedNav = true;
            navDist = navDistanceProvider(
                candidate.OriginX, candidate.OriginY, candidate.OriginZ,
                play.StandX, play.StandY, play.StandZ);
            if (!navDist.HasValue)
            {
                return Deny("STANDSPOT_UNREACHABLE", $"NoNavMeshPathToStandSpot(euclid2D={euclid2D:F0}u)");
            }
        }
        else
        {
            // Somente quando NavMeshGraph não está carregado (ex.: testes unitários sem mapa)
            navDist = euclid2D <= 32f ? euclid2D : euclid2D * 1.30f + MathF.Abs(dz) * 1.5f;
        }

        float effectiveDist = MathF.Max(0f, navDist.Value);
        float etaSeconds = effectiveDist <= 18.0f
            ? StabilizationAndEquipOverheadSec * 0.5f
            : (effectiveDist / EffectiveTransitSpeedUnitsPerSec) + StabilizationAndEquipOverheadSec;

        float roundDeadline = MathF.Max(0f, play.RoundTimeRemaining - MinRoundBufferAfterThrowSec);
        float effectiveDeadline = MathF.Min(MathF.Max(1.5f, play.PlayDeadlineSeconds), roundDeadline);

        if (etaSeconds > effectiveDeadline)
        {
            return new UtilityViabilityResult(
                false,
                "ETA_EXCEEDS_PLAY_DEADLINE",
                $"eta={etaSeconds:F1}s > deadline={effectiveDeadline:F1}s (navDist={effectiveDist:F0}u, navMesh={usedNav})",
                effectiveDist,
                etaSeconds,
                -1f,
                usedNav);
        }

        // Pontuação determinística de escolha (quanto maior, melhor candidato)
        float score = 100.0f;
        score -= etaSeconds * 6.5f;
        if (botSite == play.TargetSite && play.TargetSite != ResolvedSite.Unknown) score += 22.0f;
        else if (isOppositeSite) score -= candidate.IsAnchorRole ? 40.0f : 18.0f;
        else if (botSite == ResolvedSite.Mid) score += 6.0f;

        if (candidate.IsEntryRole && normKind is "smoke" or "molotov") score -= 8.0f; // preserva Entry para abrir espaço
        if (candidate.IsAnchorRole && !isOppositeSite && candidate.Team == CsTeam.CounterTerrorist) score += 8.0f;
        if (play.StandSpotSafety is { Approved: true } safeStand) score += safeStand.PriorityAdjustment;

        return new UtilityViabilityResult(
            true,
            "VIABLE",
            $"eta={etaSeconds:F1}s/{effectiveDeadline:F1}s (navDist={effectiveDist:F0}u, site={botSite}->{play.TargetSite}, navMesh={usedNav})",
            effectiveDist,
            etaSeconds,
            score,
            usedNav);
    }

    private static UtilityViabilityResult Deny(string code, string detail) =>
        new(false, code, detail, null, null, -1f, false);
}
