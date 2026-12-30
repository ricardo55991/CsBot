using CsBotManager.Utility;

namespace CsBotManager.Domain.Maps;

/// <summary>
/// Contrato multi-mapa para resolução de alvos contextuais de utilitárias (smoke/flash/HE/molotov) (MAP-05).
/// </summary>
public interface IMapUtilityTargetResolver
{
    string MapName { get; }

    bool TryResolveTarget(
        string? sectorOrSite,
        string? utilityKind,
        out float tx,
        out float ty,
        out float tz,
        out string resolvedSectorId);
}

public sealed class MirageUtilityTargetResolver : IMapUtilityTargetResolver
{
    public static readonly MirageUtilityTargetResolver Instance = new();

    public string MapName => "de_mirage";

    public bool TryResolveTarget(
        string? sectorOrSite,
        string? utilityKind,
        out float tx,
        out float ty,
        out float tz,
        out string resolvedSectorId) =>
        UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget(
            sectorOrSite, utilityKind, out tx, out ty, out tz, out resolvedSectorId);
}

/// <summary>
/// Resolver genérico de utilitárias baseado em chokepoints/plant_zones do <see cref="MapProfileManager"/>
/// para mapas diferentes de <c>de_mirage</c> sem resolver dedicado.
/// </summary>
public sealed class ProfileDrivenUtilityTargetResolver : IMapUtilityTargetResolver
{
    private readonly string _mapName;
    private readonly MapProfileManager _profileManager;

    public ProfileDrivenUtilityTargetResolver(string mapName, MapProfileManager profileManager)
    {
        _mapName = string.IsNullOrWhiteSpace(mapName) ? "unknown" : mapName.Trim().ToLowerInvariant();
        _profileManager = profileManager;
    }

    public string MapName => _mapName;

    public bool TryResolveTarget(
        string? sectorOrSite,
        string? utilityKind,
        out float tx,
        out float ty,
        out float tz,
        out string resolvedSectorId)
    {
        tx = 0f; ty = 0f; tz = 0f;
        resolvedSectorId = string.Empty;
        string key = (sectorOrSite ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(key)) return false;

        var profile = _profileManager.CurrentProfile;
        if (profile.Chokepoints != null)
        {
            foreach (var cp in profile.Chokepoints)
            {
                if (cp == null) continue;
                bool match =
                    string.Equals(cp.Id, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cp.Name, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cp.Sector, key, StringComparison.OrdinalIgnoreCase) ||
                    (cp.Synonyms != null && cp.Synonyms.Any(s => string.Equals(s, key, StringComparison.OrdinalIgnoreCase)));
                if (match)
                {
                    tx = cp.X;
                    ty = cp.Y;
                    tz = cp.Z;
                    resolvedSectorId = string.IsNullOrWhiteSpace(cp.Id) ? key.ToLowerInvariant() : cp.Id;
                    return true;
                }
            }
        }

        if (profile.PlantZones != null)
        {
            foreach (var kv in profile.PlantZones)
            {
                if (string.Equals(kv.Key?.Trim(), key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    tx = kv.Value.Center.X;
                    ty = kv.Value.Center.Y;
                    tz = kv.Value.Center.Z;
                    resolvedSectorId = $"site_{key.ToLowerInvariant()}";
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Registro estático thread-safe do resolvedor de alvos de utilitárias ativo para o mapa carregado (MAP-05).
/// </summary>
public static class MapUtilityTargetRegistry
{
    private static readonly object LockObj = new();
    private static readonly Dictionary<string, IMapUtilityTargetResolver> CustomByMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de_mirage"] = MirageUtilityTargetResolver.Instance
    };
    private static volatile IMapUtilityTargetResolver _active = MirageUtilityTargetResolver.Instance;

    public static IMapUtilityTargetResolver Active => _active;

    public static void Register(IMapUtilityTargetResolver resolver)
    {
        if (resolver == null || string.IsNullOrWhiteSpace(resolver.MapName)) return;
        lock (LockObj)
        {
            CustomByMap[resolver.MapName.Trim().ToLowerInvariant()] = resolver;
        }
    }

    public static IMapUtilityTargetResolver GetForMap(string? mapName, MapProfileManager? fallbackProfileManager = null)
    {
        string clean = NavGraphFileLocator.NormalizeMapName(mapName);
        lock (LockObj)
        {
            if (CustomByMap.TryGetValue(clean, out var registered))
                return registered;
        }

        if (fallbackProfileManager != null && !string.Equals(clean, "de_mirage", StringComparison.OrdinalIgnoreCase))
        {
            return new ProfileDrivenUtilityTargetResolver(clean, fallbackProfileManager);
        }

        return MirageUtilityTargetResolver.Instance;
    }

    public static IMapUtilityTargetResolver SetActiveForMap(string? mapName, MapProfileManager? profileManager = null)
    {
        var selected = GetForMap(mapName, profileManager);
        _active = selected;
        return selected;
    }

    public static void ResetToMirageDefault()
    {
        _active = MirageUtilityTargetResolver.Instance;
    }
}
