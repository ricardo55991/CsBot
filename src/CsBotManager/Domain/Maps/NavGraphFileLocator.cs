namespace CsBotManager.Domain.Maps;

/// <summary>
/// Localizador portátil e multi-mapa para arquivos <c>{map}_nav_graph.json</c> (MAP-03).
/// Remove caminhos absolutos hardcoded de máquina e aceita override via <c>CSBOT_MAP_PROFILES_DIR</c>.
/// </summary>
public static class NavGraphFileLocator
{
    public const string MapProfilesDirEnvVar = "CSBOT_MAP_PROFILES_DIR";

    private static volatile string? _registeredSearchDir;
    public static string? RegisteredSearchDirectory => _registeredSearchDir;

    public static void RegisterSearchDirectory(string? directory)
    {
        _registeredSearchDir = string.IsNullOrWhiteSpace(directory) ? null : directory.Trim();
    }

    public static string NormalizeMapName(string? mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName)) return "de_mirage";
        string clean = mapName.Trim().ToLowerInvariant();
        int slash = clean.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < clean.Length)
        {
            clean = clean[(slash + 1)..];
        }
        return clean;
    }

    public static string BuildFileName(string? mapName) =>
        $"{NormalizeMapName(mapName)}_nav_graph.json";

    public static IEnumerable<string> EnumerateCandidatePaths(string? mapName = "de_mirage", string? explicitDir = null)
    {
        string fileName = BuildFileName(mapName);

        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            yield return Path.Combine(explicitDir, fileName);
            yield return Path.Combine(explicitDir, "MapProfiles", fileName);
        }

        string? regDir = _registeredSearchDir;
        if (!string.IsNullOrWhiteSpace(regDir))
        {
            yield return Path.Combine(regDir, fileName);
            yield return Path.Combine(regDir, "MapProfiles", fileName);
        }

        string? envDir = Environment.GetEnvironmentVariable(MapProfilesDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            yield return Path.Combine(envDir, fileName);
            yield return Path.Combine(envDir, "MapProfiles", fileName);
        }

        string? asmDir = null;
        try
        {
            string loc = typeof(NavGraphFileLocator).Assembly.Location;
            if (!string.IsNullOrWhiteSpace(loc))
            {
                asmDir = Path.GetDirectoryName(loc);
            }
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(asmDir))
        {
            yield return Path.Combine(asmDir, "MapProfiles", fileName);
            yield return Path.Combine(asmDir, fileName);
        }

        string? baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            yield return Path.Combine(baseDir, "MapProfiles", fileName);
            yield return Path.Combine(baseDir, fileName);
        }

        string cwd = Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            yield return Path.Combine(cwd, "src", "CsBotManager", "MapProfiles", fileName);
            yield return Path.Combine(cwd, "MapProfiles", fileName);
        }

        var roots = new List<string>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? rootCandidate in new[] { asmDir, baseDir, cwd })
        {
            if (!string.IsNullOrWhiteSpace(rootCandidate) && seenRoots.Add(rootCandidate))
            {
                roots.Add(rootCandidate);
            }
        }

        foreach (string rootWalk in roots)
        {
            var dir = new DirectoryInfo(rootWalk);
            for (int depth = 0; depth < 7 && dir != null; depth++, dir = dir.Parent)
            {
                yield return Path.Combine(dir.FullName, "MapProfiles", fileName);
                yield return Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", fileName);
                yield return Path.Combine(dir.FullName, "plugins", "CsBotManager", "MapProfiles", fileName);
                yield return Path.Combine(dir.FullName, "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName);
                yield return Path.Combine(dir.FullName, "csgo", "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName);
                yield return Path.Combine(dir.FullName, "game", "csgo", "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName);
            }
        }
    }

    public static string? ResolveFirstExistingPath(string? mapName = "de_mirage", string? explicitDir = null)
    {
        foreach (string path in EnumerateCandidatePaths(mapName, explicitDir))
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
