using CsBotManager.Domain.Maps;

namespace CsBotManager;

/// <summary>
/// Registro centralizado e extensível de catálogos táticos macro (<see cref="IMapTacticalCatalog"/>) (MAP-06).
/// Evita que motores globais ou roteadores de chat precisem instanciar diretamente <see cref="MirageTacticalCatalog"/>.
/// </summary>
public static class MapTacticalCatalogRegistry
{
    private static readonly object LockObj = new();
    private static readonly IMapTacticalCatalog DefaultMirage = new MirageTacticalCatalog();
    private static readonly Dictionary<string, IMapTacticalCatalog> CatalogsByMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [DefaultMirage.MapName] = DefaultMirage
    };

    public static IMapTacticalCatalog DefaultCatalog => DefaultMirage;

    public static void Register(IMapTacticalCatalog catalog)
    {
        if (catalog == null || string.IsNullOrWhiteSpace(catalog.MapName)) return;
        lock (LockObj)
        {
            CatalogsByMap[NavGraphFileLocator.NormalizeMapName(catalog.MapName)] = catalog;
        }
    }

    public static bool Unregister(string? mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName)) return false;
        string clean = NavGraphFileLocator.NormalizeMapName(mapName);
        if (string.Equals(clean, DefaultMirage.MapName, StringComparison.OrdinalIgnoreCase)) return false;
        lock (LockObj)
        {
            return CatalogsByMap.Remove(clean);
        }
    }

    public static IMapTacticalCatalog GetForMap(string? mapName)
    {
        string clean = NavGraphFileLocator.NormalizeMapName(mapName);
        lock (LockObj)
        {
            if (CatalogsByMap.TryGetValue(clean, out var catalog))
                return catalog;
        }
        return DefaultMirage;
    }

    public static bool TryGetRegistered(string? mapName, out IMapTacticalCatalog catalog)
    {
        string clean = NavGraphFileLocator.NormalizeMapName(mapName);
        lock (LockObj)
        {
            return CatalogsByMap.TryGetValue(clean, out catalog!);
        }
    }

    public static IReadOnlyCollection<IMapTacticalCatalog> GetAllRegistered()
    {
        lock (LockObj)
        {
            return CatalogsByMap.Values.ToArray();
        }
    }
}
