using System;
using System.Collections.Generic;
using CsBotManager.Perception;

namespace CsBotManager.Utility;

public enum StandSpotExposureClassification
{
    NoKnownThreat = 0,
    ProtectedCover = 1,
    CoveredByAlly = 2,
    AllowedInternalContext = 3,
    ExposedPreEntryRejected = 4
}

public sealed record StandSpotSafetyInput(
    float StandX,
    float StandY,
    float StandZ,
    float BotX,
    float BotY,
    float BotZ,
    string UtilityKind,
    bool IsPostPlant,
    bool IsRetake,
    bool IsEmergency,
    bool HasCoveringAllyNearby,
    float EstimatedEquipAndBrakeSeconds,
    IReadOnlyList<PerceptionAndIntelService.KnownLegitimateThreat> KnownThreats);

public sealed record StandSpotSafetyResult(
    bool Approved,
    StandSpotExposureClassification Classification,
    string ReasonCode,
    string Detail,
    float PriorityAdjustment,
    float? ClosestExposedThreatDist2D);

/// <summary>
/// UTL-03: Avaliador geométrico multi-mapa da segurança de StandSpots com base exclusivamente
/// em ameaças legitimamente observadas pela equipe (PerceptionAndIntelService).
/// Sem hardcodes de coordenadas de mapa e sem relaxar segurança em pré-entrada.
/// </summary>
public static class StandSpotSafetyEvaluator
{
    public const float ThreatCheckMaxDistUnits = 1400.0f;
    public const float PreEntryHardRejectDistUnits = 650.0f;
    public const float PreEntryUncoveredRejectDistUnits = 1050.0f;
    public const float InternalContextPointBlankRejectUnits = 360.0f;
    public const float MidApproachCheckMinDistUnits = 120.0f;

    public static StandSpotSafetyResult Evaluate(
        StandSpotSafetyInput input,
        Func<float, float, float, float, float, float, bool?>? wallOcclusionChecker)
    {
        bool isInternalContext = input.IsPostPlant || input.IsRetake || input.IsEmergency;

        if (input.KnownThreats == null)
        {
            if (isInternalContext)
            {
                return new StandSpotSafetyResult(
                    true,
                    StandSpotExposureClassification.AllowedInternalContext,
                    "APPROVED_INTERNAL_CONTEXT_SAFETY_DATA_UNAVAILABLE",
                    $"InternalContextSafetyDataUnavailable(postPlant={input.IsPostPlant},retake={input.IsRetake},emerg={input.IsEmergency})",
                    -20.0f,
                    null);
            }

            return new StandSpotSafetyResult(
                false,
                StandSpotExposureClassification.ExposedPreEntryRejected,
                "STANDSPOT_SAFETY_DATA_UNAVAILABLE",
                "KnownThreatsUnavailable_PreEntryFailClosed",
                -100.0f,
                null);
        }

        if (input.KnownThreats.Count == 0)
        {
            return new StandSpotSafetyResult(
                true,
                StandSpotExposureClassification.NoKnownThreat,
                "APPROVED_SAFE",
                "NoKnownThreatWithin1400u",
                0f,
                null);
        }

        if (wallOcclusionChecker == null)
        {
            if (isInternalContext)
            {
                return new StandSpotSafetyResult(
                    true,
                    StandSpotExposureClassification.AllowedInternalContext,
                    "APPROVED_INTERNAL_CONTEXT_SAFETY_DATA_UNAVAILABLE",
                    $"InternalContextOcclusionUnavailable(postPlant={input.IsPostPlant},retake={input.IsRetake},emerg={input.IsEmergency},knownThreats={input.KnownThreats.Count})",
                    -20.0f,
                    null);
            }

            return new StandSpotSafetyResult(
                false,
                StandSpotExposureClassification.ExposedPreEntryRejected,
                "STANDSPOT_SAFETY_DATA_UNAVAILABLE",
                $"OcclusionCheckerUnavailable_PreEntryFailClosed(knownThreats={input.KnownThreats.Count})",
                -100.0f,
                null);
        }

        float botDx = input.StandX - input.BotX;
        float botDy = input.StandY - input.BotY;
        float botDistToStand = MathF.Sqrt(botDx * botDx + botDy * botDy);
        bool checkApproachMid = !isInternalContext && botDistToStand > MidApproachCheckMinDistUnits;
        float midX = (input.BotX + input.StandX) * 0.5f;
        float midY = (input.BotY + input.StandY) * 0.5f;
        float midZ = (input.BotZ + input.StandZ) * 0.5f + 64.0f;

        bool sawNearbyThreat = false;
        float? closestExposedDist = null;
        int closestExposedSlot = -1;

        for (int i = 0; i < input.KnownThreats.Count; i++)
        {
            var t = input.KnownThreats[i];
            float dx = t.X - input.StandX;
            float dy = t.Y - input.StandY;
            float dist2D = MathF.Sqrt(dx * dx + dy * dy);
            if (dist2D > ThreatCheckMaxDistUnits) continue;

            sawNearbyThreat = true;
            float threatEyeZ = t.Z + 64.0f;
            bool? standOccluded = wallOcclusionChecker(
                input.StandX, input.StandY, input.StandZ + 64.0f,
                t.X, t.Y, threatEyeZ);

            bool exposedAtStand = standOccluded == false;
            bool exposedOnApproach = false;
            if (!exposedAtStand && checkApproachMid)
            {
                bool? midOccluded = wallOcclusionChecker(midX, midY, midZ, t.X, t.Y, threatEyeZ);
                exposedOnApproach = midOccluded == false;
            }

            if (exposedAtStand || exposedOnApproach)
            {
                if (!closestExposedDist.HasValue || dist2D < closestExposedDist.Value)
                {
                    closestExposedDist = dist2D;
                    closestExposedSlot = t.TargetSlot;
                }
            }
        }

        if (!closestExposedDist.HasValue)
        {
            return new StandSpotSafetyResult(
                true,
                sawNearbyThreat ? StandSpotExposureClassification.ProtectedCover : StandSpotExposureClassification.NoKnownThreat,
                "APPROVED_SAFE",
                sawNearbyThreat ? "AllNearbyKnownThreatsOccludedBySolidCover" : "NoKnownThreatWithin1400u",
                sawNearbyThreat ? 12.0f : 0f,
                null);
        }

        float d = closestExposedDist.Value;
        if (isInternalContext)
        {
            if (d <= InternalContextPointBlankRejectUnits)
            {
                return new StandSpotSafetyResult(
                    false,
                    StandSpotExposureClassification.ExposedPreEntryRejected,
                    "STANDSPOT_EXPOSED_KNOWN_THREAT",
                    $"InternalContextPointBlank(dist={d:F0}u<=360u,target={closestExposedSlot})",
                    -100.0f,
                    d);
            }
            return new StandSpotSafetyResult(
                true,
                StandSpotExposureClassification.AllowedInternalContext,
                "APPROVED_INTERNAL_CONTEXT",
                $"InternalContextAllowed(postPlant={input.IsPostPlant},retake={input.IsRetake},emerg={input.IsEmergency},dist={d:F0}u)",
                -12.0f,
                d);
        }

        if (d <= PreEntryHardRejectDistUnits || (d <= PreEntryUncoveredRejectDistUnits && !input.HasCoveringAllyNearby))
        {
            return new StandSpotSafetyResult(
                false,
                StandSpotExposureClassification.ExposedPreEntryRejected,
                "STANDSPOT_EXPOSED_KNOWN_THREAT",
                $"PreEntryExposed(dist={d:F0}u,covered={input.HasCoveringAllyNearby},target={closestExposedSlot})",
                -100.0f,
                d);
        }

        if (d <= PreEntryUncoveredRejectDistUnits && input.HasCoveringAllyNearby)
        {
            return new StandSpotSafetyResult(
                true,
                StandSpotExposureClassification.CoveredByAlly,
                "APPROVED_COVERED_BY_ALLY",
                $"PreEntryExposedButCovered(dist={d:F0}u,target={closestExposedSlot})",
                -35.0f,
                d);
        }

        return new StandSpotSafetyResult(
            true,
            StandSpotExposureClassification.ProtectedCover,
            "APPROVED_SAFE",
            $"DistantExposureAccepted(dist={d:F0}u,target={closestExposedSlot})",
            -10.0f,
            d);
    }
}
