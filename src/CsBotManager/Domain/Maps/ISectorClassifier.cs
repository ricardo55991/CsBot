using CounterStrikeSharp.API.Core;

namespace CsBotManager.Domain.Maps;

/// <summary>
/// Contrato multi-mapa para classificação geográfica 3D e perímetro de plant (MAP-02).
/// Permite trocar o classificador ativo ao carregar outro perfil de mapa sem alterar consumidores globais.
/// </summary>
public interface ISectorClassifier
{
    string MapName { get; }

    SectorClassificationResult Classify(
        float x,
        float y,
        float z,
        string? nativeLastPlaceName = null,
        bool inBombZoneFlag = false);

    SectorClassificationResult ClassifyPlayer(CCSPlayerController? player);

    bool IsInsideBombsitePlantPerimeter(
        float x,
        float y,
        float z,
        string targetBombSite,
        bool inBombZoneFlag,
        string? nativeLastPlaceName,
        out string testedVolumeName,
        out float distanceToPerimeter);
}

public sealed class MirageSectorClassifierAdapter : ISectorClassifier
{
    public static readonly MirageSectorClassifierAdapter Instance = new();

    public string MapName => "de_mirage";

    public SectorClassificationResult Classify(
        float x,
        float y,
        float z,
        string? nativeLastPlaceName = null,
        bool inBombZoneFlag = false) =>
        MirageSectorClassifier.Classify(x, y, z, nativeLastPlaceName, inBombZoneFlag);

    public SectorClassificationResult ClassifyPlayer(CCSPlayerController? player) =>
        MirageSectorClassifier.ClassifyPlayer(player);

    public bool IsInsideBombsitePlantPerimeter(
        float x,
        float y,
        float z,
        string targetBombSite,
        bool inBombZoneFlag,
        string? nativeLastPlaceName,
        out string testedVolumeName,
        out float distanceToPerimeter) =>
        MirageSectorClassifier.IsInsideBombsitePlantPerimeter(
            x, y, z, targetBombSite, inBombZoneFlag, nativeLastPlaceName,
            out testedVolumeName, out distanceToPerimeter);
}

/// <summary>
/// Classificador genérico guiado por dados do <see cref="MapProfileManager"/> (spots, chokepoints e plant_zones),
/// usado para qualquer mapa diferente de <c>de_mirage</c> que não registre classificador dedicado.
/// </summary>
public sealed class ProfileDrivenSectorClassifier : ISectorClassifier
{
    private readonly string _mapName;
    private readonly MapProfileManager _profileManager;

    public ProfileDrivenSectorClassifier(string mapName, MapProfileManager profileManager)
    {
        _mapName = string.IsNullOrWhiteSpace(mapName) ? "unknown" : mapName.Trim().ToLowerInvariant();
        _profileManager = profileManager;
    }

    public string MapName => _mapName;

    public SectorClassificationResult Classify(
        float x,
        float y,
        float z,
        string? nativeLastPlaceName = null,
        bool inBombZoneFlag = false)
    {
        var profile = _profileManager.CurrentProfile;
        if (profile.PlantZones != null)
        {
            foreach (var kv in profile.PlantZones)
            {
                if (kv.Value != null && kv.Value.Contains(x, y, z))
                {
                    string site = kv.Key.Trim().ToUpperInvariant();
                    return new SectorClassificationResult
                    {
                        SectorName = $"Bomb {site}",
                        AssociatedBomb = site,
                        IsPlantZone = true,
                        Confidence = 0.95f,
                        Source = "PROFILE_PLANT_ZONE"
                    };
                }
            }
        }

        if (profile.Chokepoints != null && profile.Chokepoints.Count > 0)
        {
            MapChokepoint? bestCp = null;
            float bestDistSq = float.MaxValue;
            foreach (var cp in profile.Chokepoints)
            {
                if (cp == null) continue;
                float dx = x - cp.X;
                float dy = y - cp.Y;
                float dz = z - cp.Z;
                float dSq = dx * dx + dy * dy + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestCp = cp;
                }
            }
            if (bestCp != null)
            {
                return new SectorClassificationResult
                {
                    SectorName = string.IsNullOrWhiteSpace(bestCp.Sector) ? bestCp.Name : bestCp.Sector,
                    AssociatedBomb = string.IsNullOrWhiteSpace(bestCp.AssociatedBomb) ? "Mid" : bestCp.AssociatedBomb,
                    IsPlantZone = inBombZoneFlag,
                    Confidence = Math.Clamp(1.0f - (MathF.Sqrt(bestDistSq) / 1000f), 0.45f, 0.90f),
                    Source = "PROFILE_CHOKEPOINT_NEAREST"
                };
            }
        }

        if (profile.Spots != null && profile.Spots.Count > 0)
        {
            TacticalSpot? bestSpot = null;
            float bestDistSq = float.MaxValue;
            foreach (var s in profile.Spots)
            {
                if (s == null) continue;
                float dx = x - s.X;
                float dy = y - s.Y;
                float dz = z - s.Z;
                float dSq = dx * dx + dy * dy + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestSpot = s;
                }
            }
            if (bestSpot != null)
            {
                return new SectorClassificationResult
                {
                    SectorName = string.IsNullOrWhiteSpace(bestSpot.Sector) ? bestSpot.Name : bestSpot.Sector,
                    AssociatedBomb = string.IsNullOrWhiteSpace(bestSpot.AssociatedBombsite) ? "Mid" : bestSpot.AssociatedBombsite,
                    IsPlantZone = inBombZoneFlag,
                    Confidence = Math.Clamp(1.0f - (MathF.Sqrt(bestDistSq) / 1000f), 0.40f, 0.85f),
                    Source = "PROFILE_SPOT_NEAREST"
                };
            }
        }

        if (!string.IsNullOrWhiteSpace(nativeLastPlaceName))
        {
            return new SectorClassificationResult
            {
                SectorName = nativeLastPlaceName.Trim(),
                AssociatedBomb = inBombZoneFlag ? "Dynamic" : "Mid",
                IsPlantZone = inBombZoneFlag,
                Confidence = 0.70f,
                Source = $"NATIVE_PLACE({nativeLastPlaceName})"
            };
        }

        return new SectorClassificationResult
        {
            SectorName = "Mid",
            AssociatedBomb = "Mid",
            IsPlantZone = inBombZoneFlag,
            Confidence = 0.30f,
            Source = "PROFILE_FALLBACK_DEFAULT"
        };
    }

    public SectorClassificationResult ClassifyPlayer(CCSPlayerController? player)
    {
        var pawn = player?.PlayerPawn.Value;
        if (pawn == null || pawn.AbsOrigin == null)
        {
            return new SectorClassificationResult
            {
                SectorName = "CT Spawn",
                AssociatedBomb = "CT",
                IsPlantZone = false,
                Confidence = 0.0f,
                Source = "INVALID_PAWN"
            };
        }

        string? placeName = null;
        bool inBombZone = false;
        try { placeName = pawn.LastPlaceName; } catch { }
        try { inBombZone = pawn.InBombZone; } catch { }

        return Classify(pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z, placeName, inBombZone);
    }

    public bool IsInsideBombsitePlantPerimeter(
        float x,
        float y,
        float z,
        string targetBombSite,
        bool inBombZoneFlag,
        string? nativeLastPlaceName,
        out string testedVolumeName,
        out float distanceToPerimeter)
    {
        string siteKey = string.Equals(targetBombSite, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        testedVolumeName = $"ProfilePlantZone_{siteKey}";
        distanceToPerimeter = 999f;

        if (inBombZoneFlag)
        {
            var cls = Classify(x, y, z, nativeLastPlaceName, true);
            if (cls.AssociatedBomb.Equals(siteKey, StringComparison.OrdinalIgnoreCase) || cls.AssociatedBomb == "Dynamic")
            {
                testedVolumeName = "SOURCE2_BOMB_ZONE_FLAG";
                distanceToPerimeter = 0f;
                return true;
            }
        }

        var profile = _profileManager.CurrentProfile;
        if (profile.PlantZones != null)
        {
            MapPlantZone? zone = null;
            foreach (var kv in profile.PlantZones)
            {
                if (string.Equals(kv.Key?.Trim(), siteKey, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    zone = kv.Value;
                    break;
                }
            }
            if (zone != null)
            {
                if (zone.Contains(x, y, z))
                {
                    testedVolumeName = $"PROFILE_ZONE_{siteKey}";
                    distanceToPerimeter = 0f;
                    return true;
                }
                float d = MathF.Sqrt(zone.Distance2DSquared(x, y));
                distanceToPerimeter = MathF.Max(0f, d - zone.Radius2D);
                return distanceToPerimeter <= 120f;
            }
        }

        return false;
    }
}

/// <summary>
/// Registro estático thread-safe do classificador de setor ativo para o mapa carregado (MAP-02).
/// Mantém <see cref="MirageSectorClassifierAdapter.Instance"/> como padrão inicial para paridade total.
/// </summary>
public static class SectorClassifierRegistry
{
    private static readonly object LockObj = new();
    private static readonly Dictionary<string, ISectorClassifier> CustomByMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de_mirage"] = MirageSectorClassifierAdapter.Instance
    };
    private static volatile ISectorClassifier _active = MirageSectorClassifierAdapter.Instance;

    public static ISectorClassifier Active => _active;

    public static void Register(ISectorClassifier classifier)
    {
        if (classifier == null || string.IsNullOrWhiteSpace(classifier.MapName)) return;
        lock (LockObj)
        {
            CustomByMap[classifier.MapName.Trim().ToLowerInvariant()] = classifier;
        }
    }

    public static ISectorClassifier GetForMap(string? mapName, MapProfileManager? fallbackProfileManager = null)
    {
        string clean = NormalizeMapName(mapName);
        lock (LockObj)
        {
            if (CustomByMap.TryGetValue(clean, out var registered))
                return registered;
        }

        if (fallbackProfileManager != null && !string.Equals(clean, "de_mirage", StringComparison.OrdinalIgnoreCase))
        {
            return new ProfileDrivenSectorClassifier(clean, fallbackProfileManager);
        }

        return MirageSectorClassifierAdapter.Instance;
    }

    public static ISectorClassifier SetActiveForMap(string? mapName, MapProfileManager? profileManager = null)
    {
        var selected = GetForMap(mapName, profileManager);
        _active = selected;
        return selected;
    }

    public static void ResetToMirageDefault()
    {
        _active = MirageSectorClassifierAdapter.Instance;
    }

    private static string NormalizeMapName(string? mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName)) return "de_mirage";
        string clean = mapName.Trim().ToLowerInvariant();
        int slash = clean.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < clean.Length) clean = clean[(slash + 1)..];
        return clean;
    }
}
