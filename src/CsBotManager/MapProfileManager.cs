using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager;

public class MapProfileManager
{
    private Dictionary<string, TacticalSpot> _spotsById = new(StringComparer.OrdinalIgnoreCase);
    private sealed class ProfileIndexSnapshot
    {
        public MapProfile Profile { get; init; } = new();
        public Dictionary<string, TacticalSpot> SpotsById { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MapPlantZone> PlantZonesBySite { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<MapPlantSpot>> PlantSpotsBySite { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<TacticalSpot> CtEscapeCandidates { get; init; } = Array.Empty<TacticalSpot>();
        public IReadOnlyList<TacticalSpot> TrEscapeCandidates { get; init; } = Array.Empty<TacticalSpot>();
        public TacticalSpot? CtDefaultSafeSpot { get; init; }
        public TacticalSpot? TrDefaultSafeSpot { get; init; }
    }

    private ProfileIndexSnapshot _snapshot = BuildSnapshot(new MapProfile(), new(StringComparer.OrdinalIgnoreCase));
    private readonly object _profileLock = new();
    private readonly Random _random = new();

    public MapProfile CurrentProfile { get; private set; } = new();

    private static MapPlantZone BuildDefaultZone(string site) =>
        site.Equals("B", StringComparison.OrdinalIgnoreCase)
            ? new MapPlantZone
            {
                Center = new MapVector3 { X = -1800.0f, Y = 300.0f, Z = -160.0f },
                BoundsMin = new MapVector3 { X = -2150.0f, Y = 150.0f, Z = -220.0f },
                BoundsMax = new MapVector3 { X = -1450.0f, Y = 650.0f, Z = -100.0f },
                Radius2D = 420.0f
            }
            : new MapPlantZone
            {
                Center = new MapVector3 { X = -400.0f, Y = -2100.0f, Z = -170.0f },
                BoundsMin = new MapVector3 { X = -650.0f, Y = -2400.0f, Z = -220.0f },
                BoundsMax = new MapVector3 { X = -150.0f, Y = -1800.0f, Z = -120.0f },
                Radius2D = 380.0f
            };

    private static TacticalSpot? ResolveSpotFromMap(Dictionary<string, TacticalSpot> spotsById, string spotId)
    {
        if (string.IsNullOrEmpty(spotId)) return null;
        if (spotsById.TryGetValue(spotId, out var direct)) return direct;
        if (LegacySpotAliases.TryGetValue(spotId, out var alias) && spotsById.TryGetValue(alias, out var aliased))
            return aliased;
        return null;
    }

    private static IReadOnlyList<TacticalSpot> BuildEscapeCandidates(
        Dictionary<string, TacticalSpot> spotsById,
        string normalizedSide,
        TacticalSpot? resolvedDefault,
        TacticalSpot builtInDefault)
    {
        var list = new List<TacticalSpot>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in spotsById.Values)
        {
            if (s.Side.Equals(normalizedSide, StringComparison.OrdinalIgnoreCase) ||
                s.Side.Equals("ANY", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(s);
                seenIds.Add(s.Id);
            }
        }
        if (resolvedDefault != null && seenIds.Add(resolvedDefault.Id))
            list.Add(resolvedDefault);
        if (seenIds.Add(builtInDefault.Id))
            list.Add(builtInDefault);
        return Array.AsReadOnly(list.ToArray());
    }

    private static ProfileIndexSnapshot BuildSnapshot(MapProfile profile, Dictionary<string, TacticalSpot> spotsById)
    {
        var zones = new Dictionary<string, MapPlantZone>(StringComparer.OrdinalIgnoreCase);
        if (profile.PlantZones != null)
        {
            foreach (var kv in profile.PlantZones)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    zones[kv.Key.Trim()] = kv.Value;
            }
        }
        if (!zones.ContainsKey("A")) zones["A"] = BuildDefaultZone("A");
        if (!zones.ContainsKey("B")) zones["B"] = BuildDefaultZone("B");

        var groupedSpots = new Dictionary<string, List<MapPlantSpot>>(StringComparer.OrdinalIgnoreCase);
        if (profile.PlantSpots != null)
        {
            foreach (var ps in profile.PlantSpots)
            {
                if (ps == null || string.IsNullOrWhiteSpace(ps.Site)) continue;
                string key = ps.Site.Trim();
                if (!groupedSpots.TryGetValue(key, out var list))
                {
                    list = new List<MapPlantSpot>();
                    groupedSpots[key] = list;
                }
                list.Add(ps);
            }
        }
        var plantSpotsBySite = new Dictionary<string, IReadOnlyList<MapPlantSpot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in groupedSpots)
        {
            plantSpotsBySite[kv.Key] = Array.AsReadOnly(kv.Value.OrderBy(s => s.IsOpen ? 1 : 0).ToArray());
        }
        foreach (var kv in zones)
        {
            if (!plantSpotsBySite.ContainsKey(kv.Key))
            {
                plantSpotsBySite[kv.Key] = new[]
                {
                    new MapPlantSpot
                    {
                        Id = $"{kv.Key.ToLowerInvariant()}_zone_center",
                        Site = kv.Key.ToUpperInvariant(),
                        IsOpen = false,
                        X = kv.Value.Center.X,
                        Y = kv.Value.Center.Y,
                        Z = kv.Value.Center.Z
                    }
                };
            }
        }

        var ctDefault = ResolveSpotFromMap(spotsById, "ct_spawn_safe");
        var trDefault = ResolveSpotFromMap(spotsById, "tr_spawn_safe");
        return new ProfileIndexSnapshot
        {
            Profile = profile,
            SpotsById = spotsById,
            PlantZonesBySite = zones,
            PlantSpotsBySite = plantSpotsBySite,
            CtDefaultSafeSpot = ctDefault,
            TrDefaultSafeSpot = trDefault,
            CtEscapeCandidates = BuildEscapeCandidates(spotsById, "CT", ctDefault, BuiltInCtSpawnSafeSpot),
            TrEscapeCandidates = BuildEscapeCandidates(spotsById, "TR", trDefault, BuiltInTrSpawnSafeSpot),
        };
    }

    public void SetSpotsForTesting(IEnumerable<TacticalSpot> spots)
    {
        var newSpots = spots.ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        lock (_profileLock)
        {
            _spotsById = newSpots;
            _snapshot = BuildSnapshot(CurrentProfile, newSpots);
        }
    }

    public void LoadProfile(string? mapName, string? pluginDir = null)
    {
        if (!string.IsNullOrWhiteSpace(pluginDir))
        {
            CsBotManager.Domain.Maps.NavGraphFileLocator.RegisterSearchDirectory(pluginDir);
        }
        string cleanMap = string.IsNullOrWhiteSpace(mapName) ? "de_mirage" : mapName.ToLowerInvariant().Trim();
        string fileName = $"{cleanMap}.json";
        string filePath = string.Empty;

        var candidatePaths = new List<string>();

        if (!string.IsNullOrEmpty(pluginDir))
        {
            candidatePaths.Add(Path.Combine(pluginDir, "MapProfiles", fileName));
            candidatePaths.Add(Path.Combine(pluginDir, fileName));
        }

        string assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
        if (!string.IsNullOrEmpty(assemblyDir))
        {
            candidatePaths.Add(Path.Combine(assemblyDir, "MapProfiles", fileName));
            candidatePaths.Add(Path.Combine(assemblyDir, fileName));
        }

        foreach (var p in candidatePaths)
        {
            if (File.Exists(p))
            {
                filePath = p;
                break;
            }
        }

        if (File.Exists(filePath))
        {
            try
            {
                string json = File.ReadAllText(filePath);
                var profile = JsonSerializer.Deserialize<MapProfile>(json);
                if (profile != null && profile.Spots.Count > 0)
                {
                    var newSpots = new Dictionary<string, TacticalSpot>(StringComparer.OrdinalIgnoreCase);
                    foreach (var spot in profile.Spots)
                    {
                        newSpots[spot.Id] = spot;
                    }

                    lock (_profileLock)
                    {
                        CurrentProfile = profile;
                        _spotsById = newSpots;
                        _snapshot = BuildSnapshot(profile, newSpots);
                    }
                    CsBotManager.Domain.Maps.SectorClassifierRegistry.SetActiveForMap(cleanMap, this);
                    CsBotManager.Domain.Maps.MapUtilityTargetRegistry.SetActiveForMap(cleanMap, this);

                    MatchTelemetryLogger.SafePrintToConsole($"[MapProfileManager] Perfil universal '{profile.FriendlyName}' carregado ({newSpots.Count} spots, {profile.Chokepoints.Count} chokepoints).");
                    return;
                }
            }
            catch (Exception ex)
            {
                MatchTelemetryLogger.SafePrintToConsole($"[MapProfileManager] Erro ao ler perfil '{fileName}': {ex.Message}. Carregando perfil de contingência.");
            }
        }

        // Se o mapa não tiver um JSON específico, gera um perfil padrão genérico (Fallback Universal)
        var fallbackProfile = GenerateUniversalFallbackProfile(cleanMap);
        var fallbackSpots = new Dictionary<string, TacticalSpot>(StringComparer.OrdinalIgnoreCase);
        foreach (var spot in fallbackProfile.Spots)
        {
            fallbackSpots[spot.Id] = spot;
        }

        lock (_profileLock)
        {
            CurrentProfile = fallbackProfile;
            _spotsById = fallbackSpots;
            _snapshot = BuildSnapshot(fallbackProfile, fallbackSpots);
        }
        CsBotManager.Domain.Maps.SectorClassifierRegistry.SetActiveForMap(cleanMap, this);
        CsBotManager.Domain.Maps.MapUtilityTargetRegistry.SetActiveForMap(cleanMap, this);

        MatchTelemetryLogger.SafePrintToConsole($"[MapProfileManager] Perfil genérico universal ativado para '{cleanMap}' ({fallbackSpots.Count} spots).");
    }

    public static readonly Dictionary<string, string> LegacySpotAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ct_a_ticket_passive"] = "ct_retake_a_ticket_hold_ramp",
        ["ct_mid_window_deep_awp"] = "mid_window_right_deep",
        ["ct_b_van_peek"] = "b_van_behind_apps_hold",
        ["ct_b_site_default_crouch"] = "b_site_default_plant_box",
        ["ct_b_bench_deep"] = "b_forest_bench_hold_apps",
        ["ct_mid_window_crouch"] = "mid_window_left_awp",
        ["ct_a_firebox_oneanddone"] = "a_firebox_ninja_hold",
        ["ct_a_ninja_hide"] = "a_shadow_under_palace",
        ["ct_a_triple_jiggle"] = "a_triple_box_hold",
        ["ct_a_stairs_cross"] = "ct_retake_a_stairs_clear_site",
        ["ct_a_jungle_support"] = "ct_retake_a_jungle_entry_site",
        ["ct_a_palace_close_poke"] = "a_palace_balcony_tr",
        ["tr_staging_a_ramp"] = "tr_a_ramp_staging_wait",
        ["tr_staging_palace_room"] = "a_palace_deep_room",
        ["ct_retake_a_connector"] = "mid_connector_top_stairs",
        ["ct_mid_connector_headshot"] = "mid_connector_top_stairs",
        ["ct_b_market_door"] = "ct_retake_b_door_exit_straight",
        ["ct_b_market_window"] = "ct_retake_b_market_window_site",
        ["ct_b_short_corner"] = "b_short_pillar_hold_apps",
        ["tr_exec_a_site_default"] = "a_default_plant_headshot",
        ["tr_exec_a_triple_clear"] = "a_triple_box_hold",
        ["tr_exec_a_stairs_clear"] = "a_default_plant_headshot",
        ["tr_exec_mid_connector_push"] = "mid_connector_bottom",
        ["tr_exec_b_site_plant"] = "b_site_default_plant_box",
        ["tr_exec_b_van_clear"] = "b_van_behind_bomb_hold",
        ["tr_exec_b_market_push"] = "tr_b_tapete_window_market_awp",
        ["ct_retake_a_stairs"] = "ct_retake_a_stairs_clear_site",
        ["ct_retake_a_jungle"] = "ct_retake_a_jungle_entry_site",
        ["ct_retake_a_ticket"] = "ct_retake_a_ticket_hold_ramp",
        ["ct_retake_a_defuse_cover"] = "a_default_plant_headshot",
        ["ct_retake_b_market"] = "ct_retake_b_kitchen_entry",
        ["ct_retake_b_short"] = "b_short_pillar_hold_apps",
        ["ct_retake_b_entry"] = "ct_retake_b_kitchen_entry",
        ["ct_retake_b_defuse_cover"] = "b_site_default_plant_box",
        ["ct_retake_b_awp_cover"] = "b_forest_bench_hold_apps",
        ["tr_staging_b_apartments_house"] = "tr_b_apps_house_staging",
        ["tr_staging_b_apartments_kitchen"] = "tr_b_apps_kitchen_control",
        ["tr_staging_top_mid_boxes"] = "mid_top_mid_boxes",
        ["tr_staging_underpass_top"] = "mid_underground_sub",
        ["ct_mid_short_catwalk"] = "mid_catwalk_short",
        ["ct_mid_underpass_peek"] = "mid_underground_sub",
        ["ct_jungle_safe"] = "ct_retake_a_jungle_entry_site",
        ["tr_staging_t_roof"] = "mid_top_mid_boxes",
        ["a_sandwich_hide_control"] = "a_sandwich_sand_pit_hold_ramp",
        ["ct_spawn_safe"] = "ct_retake_a_market_to_ctspawn"
    };

    private static readonly TacticalSpot BuiltInCtSpawnSafeSpot = new()
    {
        Id = "ct_spawn_safe",
        Name = "Base CT Segura",
        Sector = "Base CT",
        Side = "CT",
        X = -1299.0f,
        Y = -1160.9f,
        Z = -168.0f,
        RecommendedStance = EngagementStance.PASSIVE_HOLD,
        AssociatedBombsite = "None",
        Usage = SpotUsage.Fallback,
        Confidence = "HIGH"
    };

    private static readonly TacticalSpot BuiltInTrSpawnSafeSpot = new()
    {
        Id = "tr_spawn_safe",
        Name = "Base TR Segura",
        Sector = "Base TR",
        Side = "TR",
        X = 1350.0f,
        Y = -950.0f,
        Z = -168.0f,
        RecommendedStance = EngagementStance.PASSIVE_HOLD,
        AssociatedBombsite = "None",
        Usage = SpotUsage.Fallback,
        Confidence = "HIGH"
    };

    public static TacticalSpot GetBuiltInSafeSpot(string? side) =>
        string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase)
            ? BuiltInTrSpawnSafeSpot
            : BuiltInCtSpawnSafeSpot;

    public TacticalSpot? GetSpotById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_profileLock)
        {
            if (_spotsById.TryGetValue(id, out var spot))
                return spot;

            if (LegacySpotAliases.TryGetValue(id, out var aliasId) && _spotsById.TryGetValue(aliasId, out var aliasSpot))
                return aliasSpot;
        }

        if (id.Equals("ct_spawn_safe", StringComparison.OrdinalIgnoreCase))
            return BuiltInCtSpawnSafeSpot;

        if (id.Equals("tr_spawn_safe", StringComparison.OrdinalIgnoreCase))
            return BuiltInTrSpawnSafeSpot;

        return null;
    }

    /// <summary>
    /// Item 1: Seleciona o spot mais seguro para fuga/save tático evitando rotas que cruzem dentro do raio de perigo da C4 (&lt;= 750u).
    /// </summary>
    public TacticalSpot SelectSafeEscapeSpot(
        float curX,
        float curY,
        float curZ,
        string side,
        float? bombX,
        float? bombY,
        float? bombZ,
        float minBombClearance = 750.0f)
    {
        string normalizedSide = string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase) ? "TR" : "CT";
        var builtInDefault = normalizedSide == "CT" ? BuiltInCtSpawnSafeSpot : BuiltInTrSpawnSafeSpot;

        ProfileIndexSnapshot snap;
        lock (_profileLock)
        {
            snap = _snapshot;
        }
        var candidates = normalizedSide == "CT" ? snap.CtEscapeCandidates : snap.TrEscapeCandidates;
        var resolvedDefault = normalizedSide == "CT" ? snap.CtDefaultSafeSpot : snap.TrDefaultSafeSpot;
        if (candidates.Count == 0)
        {
            string defaultSafeId = normalizedSide == "CT" ? "ct_spawn_safe" : "tr_spawn_safe";
            resolvedDefault = GetSpotById(defaultSafeId);
            candidates = resolvedDefault != null && !resolvedDefault.Id.Equals(builtInDefault.Id, StringComparison.OrdinalIgnoreCase)
                ? new[] { resolvedDefault, builtInDefault }
                : new[] { builtInDefault };
        }

        if (!bombX.HasValue || !bombY.HasValue)
        {
            return resolvedDefault ?? builtInDefault;
        }

        float bx = bombX.Value;
        float by = bombY.Value;

        TacticalSpot? bestSafe = null;
        float bestSafeScore = float.NegativeInfinity;
        TacticalSpot? bestFallback = null;
        float bestFallbackScore = float.NegativeInfinity;

        foreach (var spot in candidates)
        {
            float endDist = MathF.Sqrt((spot.X - bx) * (spot.X - bx) + (spot.Y - by) * (spot.Y - by));
            float pathClearance = CsBotManager.Perception.PerceptionAndIntelService.DistancePointToSegment2D(
                bx, by, curX, curY, spot.X, spot.Y);

            bool isShelterSector =
                spot.Sector.Contains("Base", StringComparison.OrdinalIgnoreCase) ||
                spot.Sector.Contains("Spawn", StringComparison.OrdinalIgnoreCase) ||
                spot.Sector.Contains("Ticket", StringComparison.OrdinalIgnoreCase) ||
                spot.Id.Contains("spawn", StringComparison.OrdinalIgnoreCase) ||
                spot.Id.Contains("ticket", StringComparison.OrdinalIgnoreCase) ||
                spot.Id.Contains("ctspawn", StringComparison.OrdinalIgnoreCase);

            float shelterBonus = isShelterSector ? 400.0f : 0.0f;
            if (spot.Side.Equals(normalizedSide, StringComparison.OrdinalIgnoreCase))
            {
                shelterBonus += 120.0f;
            }

            float travelDist = MathF.Sqrt((spot.X - curX) * (spot.X - curX) + (spot.Y - curY) * (spot.Y - curY));
            bool passesClearance = endDist > minBombClearance && pathClearance > minBombClearance;

            if (passesClearance)
            {
                float score = MathF.Min(endDist, 2200.0f) + (pathClearance * 0.6f) + shelterBonus - (travelDist * 0.25f);
                if (score > bestSafeScore)
                {
                    bestSafeScore = score;
                    bestSafe = spot;
                }
            }
            else
            {
                float fallbackScore = (endDist * 1.2f) + (pathClearance * 1.5f) + (shelterBonus * 0.5f);
                if (fallbackScore > bestFallbackScore)
                {
                    bestFallbackScore = fallbackScore;
                    bestFallback = spot;
                }
            }
        }

        return bestSafe ?? bestFallback ?? resolvedDefault ?? builtInDefault;
    }

    public MapPlantZone? GetPlantZone(string? site)
    {
        if (string.IsNullOrWhiteSpace(site)) return null;
        string normalized = site.Trim();
        ProfileIndexSnapshot snap;
        lock (_profileLock)
        {
            snap = _snapshot;
        }
        if (snap.PlantZonesBySite.TryGetValue(normalized, out var zone))
        {
            return zone;
        }
        return null;
    }

    public IReadOnlyList<MapPlantSpot> GetPlantSpotsForSite(string? site)
    {
        if (string.IsNullOrWhiteSpace(site)) return Array.Empty<MapPlantSpot>();
        string normalized = site.Trim();
        ProfileIndexSnapshot snap;
        lock (_profileLock)
        {
            snap = _snapshot;
        }
        if (snap.PlantSpotsBySite.TryGetValue(normalized, out var spots))
        {
            return spots;
        }
        if (snap.PlantZonesBySite.TryGetValue(normalized, out var zone))
        {
            return new[]
            {
                new MapPlantSpot
                {
                    Id = $"{normalized.ToLowerInvariant()}_zone_center",
                    Site = normalized.ToUpperInvariant(),
                    IsOpen = false,
                    X = zone.Center.X,
                    Y = zone.Center.Y,
                    Z = zone.Center.Z
                }
            };
        }
        return Array.Empty<MapPlantSpot>();
    }

    public MapPlantZone? GetPlantZone(BombsiteTarget site)
    {
        return site switch
        {
            BombsiteTarget.A => GetPlantZone("A"),
            BombsiteTarget.B => GetPlantZone("B"),
            _ => null
        };
    }

    public List<TacticalSpot> GetSpotsForSector(string sector, string side)
    {
        lock (_profileLock)
        {
            return _spotsById.Values
                .Where(s => s.Sector.Equals(sector, StringComparison.OrdinalIgnoreCase) &&
                           (s.Side.Equals(side, StringComparison.OrdinalIgnoreCase) || s.Side.Equals("ANY", StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    public List<TacticalSpot> GetSpotsForTeam(string side)
    {
        lock (_profileLock)
        {
            return _spotsById.Values
                .Where(s => s.Side.Equals(side, StringComparison.OrdinalIgnoreCase) || s.Side.Equals("ANY", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public TacticalSpot? PickRandomSpotForSector(string sector, string side)
    {
        var spots = GetSpotsForSector(sector, side);
        if (spots.Count == 0)
        {
            spots = GetSpotsForTeam(side);
        }
        return spots.Count > 0 ? spots[_random.Next(spots.Count)] : null;
    }

    public TacticalSpot? GetFallbackSpot(string currentSpotId)
    {
        TacticalSpot? current = null;
        lock (_profileLock)
        {
            if (_spotsById.TryGetValue(currentSpotId, out var found))
            {
                current = found;
            }
        }

        if (current != null && !string.IsNullOrEmpty(current.FallbackSpotId))
        {
            return GetSpotById(current.FallbackSpotId);
        }

        if (current != null)
        {
            string defaultSafeId = current.Side == "CT" ? "ct_spawn_safe" : "tr_spawn_safe";
            return GetSpotById(defaultSafeId);
        }

        return null;
    }

    public readonly record struct ResolvedAudioSector(
        string SectorId,
        string SectorName,
        string AssociatedBomb,
        float AnchorX,
        float AnchorY,
        float AnchorZ,
        MapChokepoint? MatchedChokepoint,
        string ResolutionSource);

    public bool TryResolveAudioSectorAt(float x, float y, float z, out ResolvedAudioSector resolved)
    {
        var cp = FindChokepointAt(x, y, z);
        if (cp != null)
        {
            resolved = new ResolvedAudioSector(
                cp.Id,
                cp.Name,
                cp.AssociatedBomb,
                cp.X,
                cp.Y,
                cp.Z,
                cp,
                "CHOKEPOINT");
            return true;
        }

        // Fallback universal multi-mapa: spot tático estático mais próximo dentro de 420u 3D
        // (jamais expõe a coordenada oculta real do inimigo como âncora).
        TacticalSpot? nearestSpot = null;
        float minSpotDistSq = 420.0f * 420.0f;
        MapProfile profile;
        lock (_profileLock)
        {
            profile = CurrentProfile;
        }
        if (profile.Spots != null)
        {
            for (int i = 0; i < profile.Spots.Count; i++)
            {
                var sp = profile.Spots[i];
                float dx = x - sp.X;
                float dy = y - sp.Y;
                float dz = z - sp.Z;
                float dSq = dx * dx + dy * dy + dz * dz;
                if (dSq <= minSpotDistSq)
                {
                    minSpotDistSq = dSq;
                    nearestSpot = sp;
                }
            }
        }
        if (nearestSpot != null)
        {
            string sectorLabel = string.IsNullOrWhiteSpace(nearestSpot.Sector) ? nearestSpot.Id : nearestSpot.Sector;
            var synCp = FindChokepointByNameOrSynonym(sectorLabel);
            string sectorId = synCp?.Id ?? NormalizeSectorSlug(sectorLabel);
            var siteRes = synCp != null
                ? MapSiteResolver.ResolveSiteCodeOnly(synCp.AssociatedBomb)
                : MapSiteResolver.Resolve(sectorLabel, this).Site;
            string assocBomb = siteRes == ResolvedSite.B ? "B"
                : siteRes == ResolvedSite.A ? "A"
                : (!string.IsNullOrWhiteSpace(synCp?.AssociatedBomb) ? synCp!.AssociatedBomb : "Mid");
            resolved = new ResolvedAudioSector(
                sectorId,
                synCp?.Name ?? sectorLabel,
                assocBomb,
                nearestSpot.X,
                nearestSpot.Y,
                nearestSpot.Z,
                synCp,
                "MAP_SPOT");
            return true;
        }

        // Fallback específico de volume 3D para de_mirage (ancora sempre no centro estático do volume).
        if (string.Equals(profile.MapName, "de_mirage", StringComparison.OrdinalIgnoreCase))
        {
            MirageSectorVolume? matchedVol = null;
            for (int i = 0; i < MirageSectorClassifier.Volumes.Count; i++)
            {
                var vol = MirageSectorClassifier.Volumes[i];
                if (vol.Contains3D(x, y, z) && (matchedVol == null || vol.Priority < matchedVol.Priority))
                {
                    matchedVol = vol;
                }
            }
            if (matchedVol != null)
            {
                var synCp = FindChokepointByNameOrSynonym(matchedVol.SectorName);
                string sectorId = synCp?.Id ?? NormalizeSectorSlug(matchedVol.SectorName);
                string assocBomb = string.IsNullOrWhiteSpace(matchedVol.AssociatedBomb) ? "Mid" : matchedVol.AssociatedBomb;
                resolved = new ResolvedAudioSector(
                    sectorId,
                    matchedVol.SectorName,
                    assocBomb,
                    matchedVol.CenterX,
                    matchedVol.CenterY,
                    matchedVol.CenterZ,
                    synCp,
                    "MIRAGE_3D_VOLUME");
                return true;
            }
        }

        resolved = default;
        return false;
    }

    private static string NormalizeSectorSlug(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "unknown";
        var sb = new System.Text.StringBuilder(raw.Length);
        bool lastUnderscore = false;
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            char nc = c switch
            {
                'á' or 'à' or 'â' or 'ã' => 'a',
                'é' or 'ê' => 'e',
                'í' => 'i',
                'ó' or 'ô' or 'õ' => 'o',
                'ú' => 'u',
                'ç' => 'c',
                _ => c
            };
            if (char.IsLetterOrDigit(nc))
            {
                sb.Append(nc);
                lastUnderscore = false;
            }
            else if (!lastUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
        }
        return sb.Length == 0 ? "unknown" : sb.ToString().TrimEnd('_');
    }

    public MapChokepoint? FindChokepointAt(float x, float y, float z)
    {
        foreach (var cp in CurrentProfile.Chokepoints)
        {
            float dx = x - cp.X;
            float dy = y - cp.Y;
            float dz = z - cp.Z;
            float distSq = (dx * dx) + (dy * dy) + (dz * dz);
            if (distSq <= (cp.Radius * cp.Radius))
            {
                return cp;
            }
        }
        return null;
    }

    public MapChokepoint? GetNearestChokepoint(Vector pos)
    {
        MapChokepoint? nearest = null;
        float minDistSq = float.MaxValue;
        foreach (var cp in CurrentProfile.Chokepoints)
        {
            float dx = pos.X - cp.X;
            float dy = pos.Y - cp.Y;
            float dz = pos.Z - cp.Z;
            float distSq = (dx * dx) + (dy * dy) + (dz * dz);
            if (distSq < minDistSq)
            {
                minDistSq = distSq;
                nearest = cp;
            }
        }
        return nearest;
    }

    public IReadOnlyList<MapChokepoint> GetChokepoints() => CurrentProfile.Chokepoints;

    public MapChokepoint? FindChokepointByNameOrSynonym(string query)
    {
        string q = query.Trim().ToLowerInvariant();
        foreach (var cp in CurrentProfile.Chokepoints)
        {
            if (cp.Id.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                cp.Name.ToLowerInvariant().Contains(q))
            {
                return cp;
            }
            if (cp.Synonyms.Any(s => s.Equals(q, StringComparison.OrdinalIgnoreCase) || q.Contains(s)))
            {
                return cp;
            }
        }
        return null;
    }

    public string ResolveVoiceSynonym(string query)
    {
        string q = query.Trim().ToLowerInvariant();
        if (CurrentProfile.VoiceSynonyms.TryGetValue(q, out var target))
        {
            return target;
        }
        foreach (var kvp in CurrentProfile.VoiceSynonyms)
        {
            if (q.Contains(kvp.Key.ToLowerInvariant()))
            {
                return kvp.Value;
            }
        }
        return query;
    }

    public Dictionary<int, TacticalSpot> GenerateEnemyTeamSetup(List<CCSPlayerController> enemyBots, CsTeam enemyTeam)
    {
        var result = new Dictionary<int, TacticalSpot>();
        if (enemyBots.Count == 0) return result;

        bool isCt = enemyTeam == CsTeam.CounterTerrorist;

        if (isCt)
        {
            var aSpots = GetSpotsForSector("Bombsite A", "CT").OrderBy(_ => _random.Next()).ToList();
            var midSpots = GetSpotsForSector("Mid", "CT").OrderBy(_ => _random.Next()).ToList();
            var bSpots = GetSpotsForSector("Bombsite B", "CT").OrderBy(_ => _random.Next()).ToList();

            var assignedSpots = new List<TacticalSpot>();

            if (aSpots.Count >= 2)
            {
                assignedSpots.Add(aSpots[0]);
                assignedSpots.Add(aSpots[1]);
            }
            else if (aSpots.Count == 1) assignedSpots.Add(aSpots[0]);

            if (midSpots.Count >= 1) assignedSpots.Add(midSpots[0]);

            if (bSpots.Count >= 2)
            {
                assignedSpots.Add(bSpots[0]);
                assignedSpots.Add(bSpots[1]);
            }
            else if (bSpots.Count == 1) assignedSpots.Add(bSpots[0]);

            for (int i = 0; i < enemyBots.Count && i < assignedSpots.Count; i++)
            {
                result[enemyBots[i].Slot] = assignedSpots[i];
            }
        }
        else // TR
        {
            List<TacticalSpot> trSpots;
            lock (_profileLock)
            {
                trSpots = _spotsById.Values
                    .Where(s => s.Side == "TR" && (s.Id.StartsWith("tr_staging_") || s.Id.Contains("staging")))
                    .OrderBy(_ => _random.Next())
                    .ToList();
            }

            for (int i = 0; i < enemyBots.Count && i < trSpots.Count; i++)
            {
                result[enemyBots[i].Slot] = trSpots[i];
            }
        }

        return result;
    }

    public TacticalSpot? ResolveBestSpot(
        BotRole role,
        BombsiteTarget targetSite,
        TacticalSpotUsage desiredUsage,
        CsTeam team,
        Vector botPosition,
        HashSet<string>? blacklistedSpotIds = null,
        HashSet<string>? occupiedSpotIds = null,
        List<CandidateSpotEvaluation>? outEvaluations = null)
    {
        string side = team == CsTeam.CounterTerrorist ? "CT" : "TR";
        List<TacticalSpot> spots;
        lock (_profileLock)
        {
            spots = _spotsById.Values.ToList();
        }

        if (spots.Count == 0) return null;

        TacticalSpot? bestSpot = null;
        float bestScore = float.NegativeInfinity;

        foreach (var spot in spots)
        {
            float score = 0f;
            var sb = new List<string>();

            // 1. Blacklist check
            bool isBlacklisted = blacklistedSpotIds != null && blacklistedSpotIds.Contains(spot.Id);
            if (isBlacklisted)
            {
                score -= 1000f;
                sb.Add("Blacklisted(-1000)");
            }

            // 2. Side matching
            if (!spot.Side.Equals("ANY", StringComparison.OrdinalIgnoreCase) &&
                !spot.Side.Equals(side, StringComparison.OrdinalIgnoreCase))
            {
                score -= 500f;
                sb.Add($"WrongSide:{spot.Side}(-500)");
            }
            else
            {
                score += 30f;
                sb.Add("SideMatch(+30)");
            }

            // 3. Bombsite Target matching
            var spotSite = PresetSpatialValidator.DetermineSpotBombsiteTarget(spot);
            if (targetSite != BombsiteTarget.None && targetSite != BombsiteTarget.Dynamic)
            {
                if (spotSite == targetSite)
                {
                    score += 100f;
                    sb.Add($"SiteMatch:{targetSite}(+100)");
                }
                else if (spotSite != BombsiteTarget.None && spotSite != BombsiteTarget.Mid)
                {
                    score -= 150f;
                    sb.Add($"WrongSite:{spotSite}vs{targetSite}(-150)");
                }
                else if (spotSite == BombsiteTarget.Mid && targetSite == BombsiteTarget.Mid)
                {
                    score += 80f;
                    sb.Add("MidMatch(+80)");
                }
            }

            // 4. Usage matching
            if (desiredUsage == TacticalSpotUsage.Staging)
            {
                if ((spot.Usage & SpotUsage.Staging) != 0 || spot.Id.Contains("staging", StringComparison.OrdinalIgnoreCase))
                {
                    score += 60f;
                    sb.Add("StagingUsage(+60)");
                }
            }
            else if (desiredUsage == TacticalSpotUsage.Execute)
            {
                if ((spot.Usage & (SpotUsage.Execute | SpotUsage.Plant)) != 0 ||
                    spot.Id.Contains("exec", StringComparison.OrdinalIgnoreCase) ||
                    spot.Id.Contains("plant", StringComparison.OrdinalIgnoreCase))
                {
                    score += 60f;
                    sb.Add("ExecuteUsage(+60)");
                }
            }
            else if (desiredUsage == TacticalSpotUsage.Retake)
            {
                if ((spot.Usage & SpotUsage.Retake) != 0 || spot.Id.Contains("retake", StringComparison.OrdinalIgnoreCase))
                {
                    score += 60f;
                    sb.Add("RetakeUsage(+60)");
                }
            }
            else if (desiredUsage == TacticalSpotUsage.Lurk)
            {
                if ((spot.Usage & SpotUsage.Lurk) != 0 || spot.Id.Contains("lurk", StringComparison.OrdinalIgnoreCase))
                {
                    score += 60f;
                    sb.Add("LurkUsage(+60)");
                }
            }

            // 5. BotRole matching
            if (spot.AllowedRoles.Contains(role))
            {
                score += 40f;
                sb.Add($"AllowedRole:{role}(+40)");
            }
            if (role == BotRole.AWPer && (spot.Id.Contains("window") || spot.Id.Contains("ticket") || spot.Id.Contains("car") || spot.Id.Contains("doors")))
            {
                score += 50f;
                sb.Add("AwpVantage(+50)");
            }
            if (role == BotRole.EntryFragger && (spot.RecommendedStance == EngagementStance.AGGRESSIVE_POKE || spot.IsOffAngle))
            {
                score += 35f;
                sb.Add("EntryAggressive(+35)");
            }
            if (role == BotRole.Anchor && spot.RecommendedStance == EngagementStance.PASSIVE_HOLD)
            {
                score += 35f;
                sb.Add("AnchorHold(+35)");
            }

            // 6. Occupancy penalty
            bool isOccupied = occupiedSpotIds != null && occupiedSpotIds.Contains(spot.Id);
            if (isOccupied)
            {
                score -= 80f;
                sb.Add("OccupiedPenalty(-80)");
            }

            // 7. Distance scoring (proximidade razoável)
            float dx = spot.X - botPosition.X;
            float dy = spot.Y - botPosition.Y;
            float dist2D = MathF.Sqrt(dx * dx + dy * dy);
            float distScore = Math.Clamp(60f - (dist2D / 60f), -30f, 30f);
            score += distScore;
            sb.Add($"Dist:{dist2D:F0}u({distScore:F1})");

            string breakdown = string.Join("; ", sb);

            outEvaluations?.Add(new CandidateSpotEvaluation(
                SpotId: spot.Id,
                SpotName: spot.Name,
                TargetSite: spotSite,
                Usage: desiredUsage,
                Score: score,
                IsBlacklisted: isBlacklisted,
                IsOccupied: isOccupied,
                DistanceToBot: dist2D,
                ScoreBreakdown: breakdown));

            if (score > bestScore)
            {
                bestScore = score;
                bestSpot = spot;
            }
        }

        return bestSpot;
    }

    public TacticalSpot? GetMatchingSpotForOrder(BotRole role, string targetArea, CsTeam team, bool isStaging)
    {
        BombsiteTarget siteTarget = BombsiteTarget.None;
        if (!BombsiteParser.TryParseBombsiteTarget(targetArea, out siteTarget))
        {
            string clean = targetArea.Trim().ToLowerInvariant();
            if (clean.Contains("rampa") || clean.Contains("palacio") || clean.Contains("fundo") || clean.Contains("areia") || clean.Contains("cabecinha") || clean.Contains("tetris"))
            {
                siteTarget = BombsiteTarget.A;
            }
            else if (clean.Contains("tapete") || clean.Contains("van") || clean.Contains("banana") || clean.Contains("apartments") || clean.Contains("catwalk"))
            {
                siteTarget = BombsiteTarget.B;
            }
            else if (clean.Contains("mid") || clean.Contains("meio") || clean.Contains("top mid") || clean.Contains("connector") || clean.Contains("window"))
            {
                siteTarget = BombsiteTarget.Mid;
            }
        }

        var desiredUsage = isStaging ? TacticalSpotUsage.Staging : TacticalSpotUsage.Execute;
        return ResolveBestSpot(role, siteTarget, desiredUsage, team, new Vector(0, 0, 0));
    }

    private MapProfile GenerateUniversalFallbackProfile(string mapName)
    {
        var profile = new MapProfile
        {
            MapName = mapName,
            FriendlyName = mapName.ToUpperInvariant()
        };

        // Adiciona chokepoints e spots genéricos universais
        profile.Chokepoints.Add(new MapChokepoint
        {
            Id = "chokepoint_a",
            Name = "Entrada Bombsite A",
            Sector = "Bombsite A",
            AssociatedBomb = "A",
            X = -1000.0f,
            Y = -400.0f,
            Z = -160.0f,
            Radius = 400.0f,
            Synonyms = new() { "a", "bomb a" }
        });

        profile.Chokepoints.Add(new MapChokepoint
        {
            Id = "chokepoint_b",
            Name = "Entrada Bombsite B",
            Sector = "Bombsite B",
            AssociatedBomb = "B",
            X = -1500.0f,
            Y = -200.0f,
            Z = -160.0f,
            Radius = 400.0f,
            Synonyms = new() { "b", "bomb b" }
        });

        // Spots padrão
        profile.Spots.Add(new TacticalSpot { Id = "ct_a_default", Name = "Defesa A Padrão", Sector = "Bombsite A", Side = "CT", X = -1200, Y = -400, Z = -160, RecommendedStance = EngagementStance.PASSIVE_HOLD });
        profile.Spots.Add(new TacticalSpot { Id = "ct_b_default", Name = "Defesa B Padrão", Sector = "Bombsite B", Side = "CT", X = -1600, Y = -200, Z = -160, RecommendedStance = EngagementStance.PASSIVE_HOLD });
        profile.Spots.Add(new TacticalSpot { Id = "ct_mid_default", Name = "Controle Meio", Sector = "Mid", Side = "CT", X = -900, Y = -800, Z = -160, RecommendedStance = EngagementStance.JIGGLE_INFO });
        profile.Spots.Add(new TacticalSpot { Id = "tr_staging_default", Name = "Staging TR", Sector = "Mid", Side = "TR", X = 400, Y = -800, Z = -160, RecommendedStance = EngagementStance.PASSIVE_HOLD });
        profile.Spots.Add(new TacticalSpot { Id = "tr_exec_a_default", Name = "Execução A", Sector = "Bombsite A", Side = "TR", X = -1100, Y = -350, Z = -160, RecommendedStance = EngagementStance.AGGRESSIVE_POKE });
        profile.Spots.Add(new TacticalSpot { Id = "tr_exec_b_default", Name = "Execução B", Sector = "Bombsite B", Side = "TR", X = -1500, Y = -150, Z = -160, RecommendedStance = EngagementStance.AGGRESSIVE_POKE });

        return profile;
    }
}
