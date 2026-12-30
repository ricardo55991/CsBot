using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using CsBotManager.Domain.Contracts;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtEdgeSemanticClass
{
    WALKABLE_DIRECT,
    WALKABLE_WITH_ALIGNMENT,
    WALKABLE_DIRECTIONAL,
    WALKABLE_WITH_ENTRY_OFFSET,
    WALKABLE_WITH_EXIT_PULL_THROUGH,
    SPECIAL_TRANSITION_REQUIRED,
    CROUCH_REQUIRED,
    JUMP_REQUIRED,
    DROP_ONLY,
    NON_WALKABLE_PHYSICALLY,
    NAVMESH_PROJECTION_ARTIFACT,
    OBSTACLE_DYNAMIC,
    UNKNOWN,
}

public enum CtEdgeTraversalProfileKind
{
    DIRECT_PORTAL,
    ALIGNED_PORTAL,
    DIRECTIONAL_PORTAL,
    ENTRY_OFFSET,
    EXIT_PULL_THROUGH,
    ALTERNATIVE_ROUTE_ONLY,
    FORBIDDEN_FOR_CT_V4,
}

public sealed record CtEdgeProfileKey(
    string MapId,
    string NavMeshSha256,
    int SourceAreaId,
    int DestinationAreaId,
    bool Directed,
    string EdgeDigest,
    string RouteFamily,
    string ProfileVersion,
    string EvidenceDigest)
{
    public static string ComputeEdgeDigest(string mapId, string navMeshSha256, int srcArea, int dstArea, bool directed, string routeFamily) =>
        CtHashUtil.Sha256Hex($"{mapId}|{navMeshSha256}|{srcArea}->{dstArea}|{directed}|{routeFamily}");

    public bool MatchesContext(string mapId, string navMeshSha256, string expectedEvidenceDigest) =>
        string.Equals(MapId, mapId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(NavMeshSha256, navMeshSha256, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(EvidenceDigest, expectedEvidenceDigest, StringComparison.OrdinalIgnoreCase);
}

public sealed record CtVec3(float X, float Y, float Z) : IWorldPoint3D;

public sealed record PositioningV4CtEdgeTraversalProfile(
    CtEdgeProfileKey Key,
    CtEdgeTraversalProfileKind Kind,
    CtEdgeSemanticClass SemanticClass,
    CtVec3 EntryTarget,
    CtVec3 AlignmentTarget,
    CtVec3 CrossingTarget,
    CtVec3 ExitTarget,
    double AllowedLateralMinU,
    double AllowedLateralMaxU,
    double MinSignedCrossingU,
    double MaxZDeltaU,
    double MinClearanceU,
    string SteeringFallbackPolicy,
    int LocalTimeoutMs,
    CtVec3 RecoveryPoint,
    string EvidenceOrigin,
    int ProbeTrials,
    double ProbeSuccessRate,
    double CrossingLateralMinU = -20.0,
    double CrossingLateralMaxU = 20.0,
    double ExitCorridorMinU = -36.0,
    double ExitCorridorMaxU = 36.0,
    double MinLongitudinalExitProgressU = 12.0,
    double MaxAllowedBacktrackU = 18.0)
{
    public bool IsForbiddenForCtV4 =>
        Kind is CtEdgeTraversalProfileKind.FORBIDDEN_FOR_CT_V4 or CtEdgeTraversalProfileKind.ALTERNATIVE_ROUTE_ONLY ||
        SemanticClass is CtEdgeSemanticClass.JUMP_REQUIRED or CtEdgeSemanticClass.CROUCH_REQUIRED
            or CtEdgeSemanticClass.SPECIAL_TRANSITION_REQUIRED or CtEdgeSemanticClass.DROP_ONLY
            or CtEdgeSemanticClass.NON_WALKABLE_PHYSICALLY;

    public bool IsSpecialMovement =>
        SemanticClass is CtEdgeSemanticClass.JUMP_REQUIRED or CtEdgeSemanticClass.CROUCH_REQUIRED
            or CtEdgeSemanticClass.SPECIAL_TRANSITION_REQUIRED or CtEdgeSemanticClass.DROP_ONLY;
}

/// <summary>
/// Registro específico de perfis físicos de aresta CT V4 para de_mirage.
/// Toda lookup valida MapId, NavMeshSha256, direção exata e EvidenceDigest (fail-closed em mismatch).
/// Nenhum hardcode de area_id existe fora deste registro de mapa.
/// </summary>
public sealed class PositioningV4CtEdgeProfileRegistry
{
    public const string MirageMapId = "de_mirage";
    public const string MirageNavMeshSha256 = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13";
    public const string MirageR2EvidenceDigest = "bd4b8389b0c7352fb29bd1027c35fb0e130733f535ed743971c7b3b9e90d4fe3";
    public const string ProfileVersion = "r2_v1";

    private readonly string _mapId;
    private readonly string _navMeshSha256;
    private readonly string _evidenceDigest;
    private readonly Dictionary<(int Src, int Dst), PositioningV4CtEdgeTraversalProfile> _profiles = new();
    private readonly Dictionary<(int Entry, int Anchor), PositioningV4CtPortalChainProfile> _portalChains = new();
    private readonly Dictionary<int, List<PositioningV4CtPortalChainProfile>> _portalChainsByEntry = new();
    private readonly HashSet<int> _forbiddenAreas = new();

    public string MapId => _mapId;
    public string NavMeshSha256 => _navMeshSha256;
    public string EvidenceDigest => _evidenceDigest;
    public int ProfileCount => _profiles.Count;
    public int PortalChainCount => _portalChains.Count;

    public const string SupersededLegacyMarketDoorStatus = "RUNTIME_DISABLED_SUPERSEDED_BY_PORTAL_CHAIN";

    /// <summary>
    /// Gate 3A-R1 (Defeito Crítico #1): a aresta single-edge legada 1451->1449 foi
    /// permanentemente substituída pela PortalChain 1451->1449->1448->1445->1446 e é
    /// proibida em runtime (fail-closed) para qualquer rota ou fixture.
    /// </summary>
    public static bool IsSupersededLegacyEdge(int sourceAreaId, int destinationAreaId) =>
        sourceAreaId == 1451 && destinationAreaId == 1449;

    public PositioningV4CtEdgeProfileRegistry(
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        IEnumerable<PositioningV4CtEdgeTraversalProfile> profiles,
        IEnumerable<int>? forbiddenAreas = null,
        IEnumerable<PositioningV4CtPortalChainProfile>? portalChains = null)
    {
        _mapId = mapId;
        _navMeshSha256 = navMeshSha256;
        _evidenceDigest = evidenceDigest;
        foreach (var p in profiles)
        {
            // Proibido criar perfil físico auto-referente (source == destination)
            if (p.Key.SourceAreaId == p.Key.DestinationAreaId) continue;
            // Gate 3A-R1: proibido registrar perfil legado 1451->1449 substituído por PortalChain
            if (IsSupersededLegacyEdge(p.Key.SourceAreaId, p.Key.DestinationAreaId)) continue;
            if (p.Key.MatchesContext(mapId, navMeshSha256, evidenceDigest))
                _profiles[(p.Key.SourceAreaId, p.Key.DestinationAreaId)] = p;
        }
        if (portalChains != null)
        {
            foreach (var c in portalChains)
            {
                if (!c.ProfileKey.MatchesContext(mapId, navMeshSha256, evidenceDigest)) continue;
                _portalChains[(c.EntryArea, c.AnchorExitArea)] = c;
                if (!_portalChainsByEntry.TryGetValue(c.EntryArea, out var bucket))
                {
                    bucket = new List<PositioningV4CtPortalChainProfile>();
                    _portalChainsByEntry[c.EntryArea] = bucket;
                }
                bucket.Add(c);
            }
        }
        if (forbiddenAreas != null)
        {
            foreach (int a in forbiddenAreas) _forbiddenAreas.Add(a);
        }
    }

    public bool IsContextValid(string mapId, string navMeshSha256, string evidenceDigest) =>
        string.Equals(_mapId, mapId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_navMeshSha256, navMeshSha256, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_evidenceDigest, evidenceDigest, StringComparison.OrdinalIgnoreCase);

    public bool TryGetProfile(
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        int sourceAreaId,
        int destinationAreaId,
        out PositioningV4CtEdgeTraversalProfile? profile,
        out bool contextMismatch)
    {
        if (sourceAreaId == destinationAreaId || IsSupersededLegacyEdge(sourceAreaId, destinationAreaId))
        {
            profile = null;
            contextMismatch = false;
            return false;
        }
        if (!IsContextValid(mapId, navMeshSha256, evidenceDigest))
        {
            profile = null;
            contextMismatch = true;
            return false;
        }
        contextMismatch = false;
        return _profiles.TryGetValue((sourceAreaId, destinationAreaId), out profile);
    }

    public bool TryGetPortalChain(
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        int entryAreaId,
        int anchorExitAreaId,
        out PositioningV4CtPortalChainProfile? chain,
        out bool contextMismatch)
    {
        if (!IsContextValid(mapId, navMeshSha256, evidenceDigest))
        {
            chain = null;
            contextMismatch = true;
            return false;
        }
        contextMismatch = false;
        return _portalChains.TryGetValue((entryAreaId, anchorExitAreaId), out chain);
    }

    /// <summary>
    /// Default-deny: casa PortalChain SOMENTE se orderedNavAreas[startIndex..] contiver
    /// exatamente EntryArea -> OrderedTransitAreas -> AnchorExitArea.
    /// </summary>
    public bool TryMatchPortalChainAt(
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        IReadOnlyList<int> orderedNavAreas,
        int startIndex,
        out PositioningV4CtPortalChainProfile? chain,
        out bool contextMismatch)
    {
        if (!IsContextValid(mapId, navMeshSha256, evidenceDigest))
        {
            chain = null;
            contextMismatch = true;
            return false;
        }
        contextMismatch = false;
        if (orderedNavAreas != null && startIndex >= 0 && startIndex < orderedNavAreas.Count &&
            _portalChainsByEntry.TryGetValue(orderedNavAreas[startIndex], out var candidates))
        {
            foreach (var cand in candidates)
            {
                if (cand.MatchesExactRouteSequence(orderedNavAreas, startIndex))
                {
                    chain = cand;
                    return true;
                }
            }
        }
        chain = null;
        return false;
    }

    public bool IsAreaForbiddenForCtV4(string mapId, string navMeshSha256, string evidenceDigest, int areaId)
    {
        if (!IsContextValid(mapId, navMeshSha256, evidenceDigest)) return true; // fail-closed
        return _forbiddenAreas.Contains(areaId);
    }

    public bool IsEdgeForbiddenForCtV4(string mapId, string navMeshSha256, string evidenceDigest, int srcArea, int dstArea)
    {
        if (!IsContextValid(mapId, navMeshSha256, evidenceDigest)) return true; // fail-closed
        if (_forbiddenAreas.Contains(srcArea) || _forbiddenAreas.Contains(dstArea)) return true;
        if (_profiles.TryGetValue((srcArea, dstArea), out var p) && p.IsForbiddenForCtV4) return true;
        return false;
    }

    private static readonly ConcurrentDictionary<string, PositioningV4CtEdgeProfileRegistry> CachedRegistries = new(StringComparer.OrdinalIgnoreCase);

    public static PositioningV4CtEdgeProfileRegistry GetCachedForMap(string mapId, string? explicitDir = null)
    {
        string cleanMap = CsBotManager.Domain.Maps.NavGraphFileLocator.NormalizeMapName(mapId);
        string cacheKey = string.IsNullOrWhiteSpace(explicitDir) ? cleanMap : $"{cleanMap}|{Path.GetFullPath(explicitDir)}";
        return CachedRegistries.GetOrAdd(cacheKey, _ => CreateForMap(cleanMap, explicitDir));
    }

    public static void ClearCacheForTesting() => CachedRegistries.Clear();

    public static PositioningV4CtEdgeProfileRegistry CreateEmptyForMap(string mapId, string navMeshSha256, string evidenceDigest) =>
        new(mapId, navMeshSha256, evidenceDigest, Array.Empty<PositioningV4CtEdgeTraversalProfile>());

    /// <summary>
    /// Carrega o registro de perfis CT V4 para o mapa informado a partir de JSON externo (MAP-07),
    /// com fallback determinístico embutido exclusivamente para de_mirage.
    /// </summary>
    public static PositioningV4CtEdgeProfileRegistry CreateForMap(string mapId, string? explicitDir = null)
    {
        string cleanMap = CsBotManager.Domain.Maps.NavGraphFileLocator.NormalizeMapName(mapId);
        string? path = PositioningV4CtEdgeProfileLoader.ResolveFirstExistingPath(cleanMap, explicitDir);
        if (!string.IsNullOrWhiteSpace(path))
        {
            string? expectedNav = string.Equals(cleanMap, MirageMapId, StringComparison.OrdinalIgnoreCase) ? MirageNavMeshSha256 : null;
            string? expectedEv = string.Equals(cleanMap, MirageMapId, StringComparison.OrdinalIgnoreCase) ? MirageR2EvidenceDigest : null;
            if (PositioningV4CtEdgeProfileLoader.TryLoadFromFile(path, cleanMap, expectedNav, expectedEv, out var loaded, out _) &&
                loaded != null)
            {
                return loaded;
            }
        }

        if (string.Equals(cleanMap, MirageMapId, StringComparison.OrdinalIgnoreCase))
        {
            return CreateDefaultMirageR2();
        }

        return CreateEmptyForMap(cleanMap, string.Empty, string.Empty);
    }

    public static PositioningV4CtEdgeProfileRegistry CreateDefaultMirageR2()
    {
        static PositioningV4CtEdgeTraversalProfile Build(
            int src, int dst, string family, CtEdgeTraversalProfileKind kind, CtEdgeSemanticClass sem,
            CtVec3 entry, CtVec3 align, CtVec3 cross, CtVec3 exitPt,
            double latMin, double latMax, double minCross, int timeoutMs, CtVec3 recPt,
            int trials, double rate,
            double crossLatMin = -20.0, double crossLatMax = 20.0,
            double exitLatMin = -36.0, double exitLatMax = 36.0,
            double minExitProg = 14.0, double maxBacktrack = 18.0)
        {
            string digest = CtEdgeProfileKey.ComputeEdgeDigest(MirageMapId, MirageNavMeshSha256, src, dst, true, family);
            var key = new CtEdgeProfileKey(MirageMapId, MirageNavMeshSha256, src, dst, true, digest, family, ProfileVersion, MirageR2EvidenceDigest);
            return new PositioningV4CtEdgeTraversalProfile(
                key, kind, sem, entry, align, cross, exitPt,
                latMin, latMax, minCross, 18.0, 24.0,
                "LOCAL_RECOVERY_7_STEP_FAIL_CLOSED", timeoutMs, recPt,
                "PHYSICAL_PROBE_REAL", trials, rate,
                crossLatMin, crossLatMax, exitLatMin, exitLatMax, minExitProg, maxBacktrack);
        }

        var list = new List<PositioningV4CtEdgeTraversalProfile>
        {
            // B Kitchen Window (0/15 na sonda física real sem jump/crouch, parapeito +40u) -> FORBIDDEN_FOR_CT_V4
            Build(1737, 1733, "B_KITCHEN_WINDOW", CtEdgeTraversalProfileKind.FORBIDDEN_FOR_CT_V4, CtEdgeSemanticClass.JUMP_REQUIRED,
                new(-1920, -335, -164), new(-1920, -320, -164), new(-1920, -275, -124), new(-1920, -215, -164),
                0, 0, 0, 0, new(-1920, -350, -164), 15, 0.0, 0, 0, 0, 0, 0, 0),
            Build(1735, 1733, "B_KITCHEN_WINDOW", CtEdgeTraversalProfileKind.FORBIDDEN_FOR_CT_V4, CtEdgeSemanticClass.JUMP_REQUIRED,
                new(-1920, -345, -164), new(-1920, -320, -164), new(-1920, -275, -124), new(-1920, -215, -164),
                0, 0, 0, 0, new(-1920, -360, -164), 15, 0.0, 0, 0, 0, 0, 0, 0),

            // Market Entry Ramp 1557->1556 (Stage 2-R2.2 Fase D: perfil dedicado próprio, NÃO herdado de Market Door)
            Build(1557, 1556, "MARKET_ENTRY_RAMP", CtEdgeTraversalProfileKind.ALIGNED_PORTAL, CtEdgeSemanticClass.WALKABLE_WITH_ALIGNMENT,
                new(-1667.5f, -861.5f, -170.7f), new(-1658.2f, -835.2f, -167.3f), new(-1658.2f, -835.2f, -167.3f), new(-1649.0f, -809.0f, -164.0f),
                -22, 22, 18, 2500, new(-1670.0f, -875.0f, -171.0f), 15, 1.0,
                crossLatMin: -26, crossLatMax: 26, exitLatMin: -36, exitLatMax: 36, minExitProg: 12, maxBacktrack: 18),

            // Market Door (15/15 FWD_TO_B; 9/9 REV_TO_CT em x=-1626..-1614) com ExitCorridorInterval separado
            // Nota Gate 3A-R1: o perfil legado single-edge 1451->1449 (ExitTarget -1614,-620,-164) foi REMOVIDO
            // do registro de runtime (RUNTIME_DISABLED_SUPERSEDED_BY_PORTAL_CHAIN) e substituído pela PortalChain
            // 1451 -> [1449, 1448, 1445] -> 1446 registrada em portalChains abaixo.
            Build(1535, 1451, "MARKET_DOOR", CtEdgeTraversalProfileKind.ALIGNED_PORTAL, CtEdgeSemanticClass.WALKABLE_DIRECTIONAL,
                new(-1614, -850, -164), new(-1614, -810, -164), new(-1614, -750, -164), new(-1614, -670, -164),
                -12, 12, 20, 2500, new(-1614, -860, -164), 15, 1.0,
                crossLatMin: -16, crossLatMax: 16, exitLatMin: -26, exitLatMax: 26, minExitProg: 14, maxBacktrack: 18),
            Build(1449, 1451, "MARKET_DOOR", CtEdgeTraversalProfileKind.DIRECTIONAL_PORTAL, CtEdgeSemanticClass.WALKABLE_DIRECTIONAL,
                new(-1620, -640, -164), new(-1620, -700, -164), new(-1620, -760, -164), new(-1620, -840, -164),
                -8, 6, 20, 2500, new(-1620, -620, -164), 15, 0.6,
                crossLatMin: -12, crossLatMax: 10, exitLatMin: -24, exitLatMax: 24, minExitProg: 14, maxBacktrack: 18),

            // Jungle / Sniper's Nest (8/15 na sonda física; alinhamento + pull-through)
            Build(1325, 1387, "JUNGLE_NEST", CtEdgeTraversalProfileKind.ALIGNED_PORTAL, CtEdgeSemanticClass.WALKABLE_WITH_ALIGNMENT,
                new(-950, -1432, -163), new(-990, -1432, -163), new(-1035, -1428, -163), new(-1085, -1420, -163),
                -18, 18, 20, 2500, new(-935, -1432, -163), 15, 0.5333,
                crossLatMin: -24, crossLatMax: 24, exitLatMin: -40, exitLatMax: 40, minExitProg: 14, maxBacktrack: 18),

            // Ticket Booth / CT Spawn (14/15 e 12/15 na sonda física) com ExitCorridorInterval derivado da área 2179/2441
            Build(2480, 2441, "TICKET_CT", CtEdgeTraversalProfileKind.EXIT_PULL_THROUGH, CtEdgeSemanticClass.WALKABLE_WITH_EXIT_PULL_THROUGH,
                new(-1155, -2430, -172), new(-1120, -2410, -168), new(-1075, -2380, -164), new(-1015, -2330, -164),
                -30, 30, 20, 2500, new(-1165, -2445, -174), 15, 0.9333,
                crossLatMin: -36, crossLatMax: 36, exitLatMin: -56, exitLatMax: 56, minExitProg: 14, maxBacktrack: 20),
            Build(2272, 2179, "TICKET_CT", CtEdgeTraversalProfileKind.EXIT_PULL_THROUGH, CtEdgeSemanticClass.WALKABLE_WITH_EXIT_PULL_THROUGH,
                new(-785, -2255, -176), new(-750, -2240, -176), new(-715, -2220, -176), new(-665, -2195, -176),
                -24, 24, 20, 2500, new(-800, -2260, -176), 15, 0.80,
                crossLatMin: -32, crossLatMax: 32, exitLatMin: -56, exitLatMax: 56, minExitProg: 14, maxBacktrack: 20),
        };

        // Área 1733 = parapeito elevado da janela de B Kitchen (+40u), exclusiva para exclusão CT V4
        // Registro exclusivo de PortalChain para Market Door (Gate 3A.2): 1451 -> [1449, 1448, 1445] -> 1446
        var portalChains = new[] { PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1() };
        return new PositioningV4CtEdgeProfileRegistry(
            MirageMapId, MirageNavMeshSha256, MirageR2EvidenceDigest, list,
            forbiddenAreas: new[] { 1733 },
            portalChains: portalChains);
    }
}
