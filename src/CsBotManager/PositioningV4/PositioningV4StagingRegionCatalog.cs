using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4;

public sealed record NavigationStagingRegion(
    string RegionId,
    string Bombsite,
    string Corridor,
    string[] AllowedIntents,
    string[] AllowedRoles,
    int Capacity,
    double MinInterBotDistanceUnits,
    double ArrivalToleranceUnits,
    double TimeoutMs,
    string SafeWeaponState,
    string NextPhase);

/// <summary>
/// Catalogo imutavel de regioes de transito/sincronizacao V4 (NAO sao spots taticos finais,
/// NAO alteram de_mirage.json, AuthoritativeCanaryMask nem catalogo ONNX de 53 spots).
/// </summary>
public static class PositioningV4StagingRegionCatalog
{
    public static readonly IReadOnlyDictionary<string, NavigationStagingRegion> Regions =
        new Dictionary<string, NavigationStagingRegion>(StringComparer.OrdinalIgnoreCase)
        {
            ["STAGING_A_RAMP_APPROACH"] = new(
                "STAGING_A_RAMP_APPROACH", "A", "T_SPAWN_TO_A_RAMP",
                new[] { "A_EXECUTE", "A_SPLIT" }, new[] { "SUPPORT", "LURK" },
                2, 48.0, 110.0, 3000.0, "PRIMARY_REQUIRED", "SYNCHRONIZED_RELEASE"),
            ["STAGING_A_PALACE_APPROACH"] = new(
                "STAGING_A_PALACE_APPROACH", "A", "T_SPAWN_TO_A_PALACE",
                new[] { "A_EXECUTE", "A_SPLIT" }, new[] { "SUPPORT", "LURK" },
                2, 48.0, 110.0, 3000.0, "PRIMARY_REQUIRED", "SYNCHRONIZED_RELEASE"),
            ["STAGING_B_APPS_APPROACH"] = new(
                "STAGING_B_APPS_APPROACH", "B", "B_APPS",
                new[] { "B_EXECUTE", "B_SPLIT" }, new[] { "SUPPORT", "LURK" },
                2, 48.0, 110.0, 3000.0, "PRIMARY_REQUIRED", "SYNCHRONIZED_RELEASE"),
            ["STAGING_B_SHORT_APPROACH"] = new(
                "STAGING_B_SHORT_APPROACH", "B", "T_SPAWN_MID_TO_B_SHORT",
                new[] { "B_EXECUTE", "B_SPLIT" }, new[] { "SUPPORT", "LURK" },
                2, 48.0, 110.0, 3000.0, "PRIMARY_REQUIRED", "SYNCHRONIZED_RELEASE"),
            ["STAGING_MID_INITIAL_CONTROL"] = new(
                "STAGING_MID_INITIAL_CONTROL", "Mid", "T_SPAWN_TO_MID",
                new[] { "A_SPLIT", "B_SPLIT", "MID_CONTROL_TO_A", "MID_CONTROL_TO_B" }, new[] { "SUPPORT", "LURK" },
                2, 48.0, 110.0, 3000.0, "PRIMARY_REQUIRED", "SYNCHRONIZED_RELEASE"),
        };

    public static NavigationStagingRegion ResolveRegionForSpot(string spotId, CanonicalSector sector)
    {
        if (sector == CanonicalSector.A)
            return spotId.Contains("palace", StringComparison.OrdinalIgnoreCase)
                ? Regions["STAGING_A_PALACE_APPROACH"]
                : Regions["STAGING_A_RAMP_APPROACH"];
        if (sector == CanonicalSector.B)
            return (spotId.Contains("apps", StringComparison.OrdinalIgnoreCase) || spotId.Contains("tapete", StringComparison.OrdinalIgnoreCase))
                ? Regions["STAGING_B_APPS_APPROACH"]
                : Regions["STAGING_B_SHORT_APPROACH"];
        return Regions["STAGING_MID_INITIAL_CONTROL"];
    }
}
