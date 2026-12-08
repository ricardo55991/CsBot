using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4;

public sealed record PortalOverrideQuery(
    string MapName,
    string Side,
    string Planner,
    string Corridor,
    int SourceAreaId,
    int DestinationAreaId,
    string Intent,
    string FinalSpotId,
    string NavMeshSha256,
    string GeometryProbeDigest,
    bool V4FlagsEnabled,
    bool PrimaryWeaponReady,
    int BotSlot);

public sealed record PortalOverrideDecision(
    bool Allowed,
    string Reason,
    string FrontierId,
    double WallToWallClearanceUnits,
    double EffectiveBodyClearanceUnits,
    bool RequiresCorridorToken);

public sealed record PhysicallyCertifiedPortalEdgeSpec(
    string FrontierId,
    int SourceAreaId,
    int DestinationAreaId,
    double NavMeshErodedWidthUnits,
    double MeasuredWallToWallUnits,
    double EffectiveBodyClearanceUnits,
    int ForwardTrialsCompleted,
    int ReverseTrialsCompleted);

/// <summary>
/// Macrofase 2B.12-R1 (Opcao E2, Itens 3, 4, 5, 8 e 12):
/// Excecao fisica especifica baseada em evidencia runtime 60/60 no servidor CS2 (de_mirage),
/// estritamente restrita ao Positioning V4 no corredor B Apps (direcao FORWARD TR).
/// NAO altera MinPortalWidthUnits=24.0u, NavMeshGraph.GetPortalWidth, V3, TR_SINGLE ou CT.
/// Qualquer divergencia de mapa, hash, area, direcao, arma ou flag resulta em rejeicao fail-closed.
/// </summary>
public sealed class PositioningV4PhysicallyCertifiedPortalOverride
{
    public const string CertifiedMap = "de_mirage";
    public const string CertifiedSide = "TR";
    public const string CertifiedPlanner = "POSITIONING_V4";
    public const string CertifiedCorridor = "B_APPS";
    public const double MinRequiredWallToWallUnits = 42.0;
    public const double MinRequiredBodyClearanceUnits = 32.0;
    public const string FrozenDeMirageNavMeshSha256 = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13";
    public const string PhaseDGeometryProbeDigest = "5c7028f383ff7ed04046d91176f27b169b0c51c45718c3c3b7beeb4bae72ac3d";

    private static readonly HashSet<string> AuthorizedIntents = new(StringComparer.OrdinalIgnoreCase)
    {
        "B_EXECUTE",
        "B_SPLIT",
    };

    private static readonly HashSet<string> AuthorizedFinalSpots = new(StringComparer.OrdinalIgnoreCase)
    {
        "tr_b_apps_house_staging",
        "tr_b_tapete_window_market_awp",
    };

    private static readonly Dictionary<(int From, int To), PhysicallyCertifiedPortalEdgeSpec> ForwardCertifiedEdges = new()
    {
        [(492, 516)] = new("TV_ROOM_DOOR_492_537", 492, 516, 16.50, 47.91, 47.91, 15, 15),
        [(516, 527)] = new("TV_ROOM_DOOR_492_537", 516, 527, 10.50, 47.91, 47.91, 15, 15),
        [(527, 535)] = new("TV_ROOM_DOOR_492_537", 527, 535, 10.50, 47.91, 47.91, 15, 15),
        [(535, 537)] = new("TV_ROOM_DOOR_492_537", 535, 537, 14.78, 47.91, 47.91, 15, 15),
        [(1139, 1219)] = new("B_APPS_TAPETE_DOOR_1139_1224", 1139, 1219, 5.99, 143.93, 143.93, 15, 15),
        [(1219, 1224)] = new("B_APPS_TAPETE_DOOR_1139_1224", 1219, 1224, 17.84, 143.93, 143.93, 15, 15),
    };

    private static readonly HashSet<(int From, int To)> ReverseDiagnosticOnlyEdges = new()
    {
        (516, 492), (527, 516), (535, 527), (537, 535),
        (1219, 1139), (1224, 1219),
    };

    private readonly string _expectedNavMeshSha256;
    private readonly string _expectedProbeDigest;
    private readonly ConcurrentDictionary<string, (int BotSlot, int AcquiredTick)> _activeCorridorTokens = new(StringComparer.OrdinalIgnoreCase);

    public int CertifiedForwardEdgeCount => ForwardCertifiedEdges.Count;

    public PositioningV4PhysicallyCertifiedPortalOverride(
        string? expectedNavMeshSha256 = null,
        string? expectedProbeDigest = null)
    {
        _expectedNavMeshSha256 = string.IsNullOrWhiteSpace(expectedNavMeshSha256)
            ? FrozenDeMirageNavMeshSha256
            : expectedNavMeshSha256.Trim().ToLowerInvariant();
        _expectedProbeDigest = string.IsNullOrWhiteSpace(expectedProbeDigest)
            ? PhaseDGeometryProbeDigest
            : expectedProbeDigest.Trim().ToLowerInvariant();
    }

    public PortalOverrideDecision Evaluate(PortalOverrideQuery q)
    {
        if (q == null)
            return Reject("NULL_QUERY");
        if (!q.V4FlagsEnabled)
            return Reject("V4_FEATURE_FLAGS_DISABLED");
        if (!string.Equals(q.MapName, CertifiedMap, StringComparison.OrdinalIgnoreCase))
            return Reject("MAP_SCOPE_MISMATCH");
        if (!string.Equals(q.Side, CertifiedSide, StringComparison.OrdinalIgnoreCase))
            return Reject("SIDE_SCOPE_MISMATCH");
        if (!string.Equals(q.Planner, CertifiedPlanner, StringComparison.OrdinalIgnoreCase))
            return Reject("PLANNER_SCOPE_MISMATCH");
        if (!string.Equals(q.Corridor, CertifiedCorridor, StringComparison.OrdinalIgnoreCase))
            return Reject("CORRIDOR_SCOPE_MISMATCH");
        if (!string.Equals(q.NavMeshSha256?.Trim(), _expectedNavMeshSha256, StringComparison.OrdinalIgnoreCase))
            return Reject("NAVMESH_SHA256_MISMATCH");
        if (!string.Equals(q.GeometryProbeDigest?.Trim(), _expectedProbeDigest, StringComparison.OrdinalIgnoreCase))
            return Reject("GEOMETRY_PROBE_DIGEST_MISMATCH");
        if (!AuthorizedIntents.Contains(q.Intent ?? string.Empty))
            return Reject("INTENT_OUT_OF_CLOSED_SCOPE");
        if (!AuthorizedFinalSpots.Contains(q.FinalSpotId ?? string.Empty))
            return Reject("FINAL_SPOT_OUT_OF_CLOSED_SCOPE");
        if (!q.PrimaryWeaponReady)
            return Reject("PRIMARY_WEAPON_NOT_READY_BEFORE_CHOKE");

        var edge = (q.SourceAreaId, q.DestinationAreaId);
        if (ReverseDiagnosticOnlyEdges.Contains(edge))
            return Reject("REVERSE_DIRECTION_NOT_AUTHORIZED_FOR_TR");

        if (!ForwardCertifiedEdges.TryGetValue(edge, out var spec))
            return Reject("EDGE_NOT_IN_CERTIFIED_B_APPS_OVERRIDE_SET");

        if (spec.MeasuredWallToWallUnits < MinRequiredWallToWallUnits || spec.EffectiveBodyClearanceUnits < MinRequiredBodyClearanceUnits)
            return Reject("CLEARANCE_BELOW_MINIMUM");

        return new PortalOverrideDecision(
            Allowed: true,
            Reason: "B_APPS_PHYSICAL_PORTAL_OVERRIDE_ALLOWED",
            FrontierId: spec.FrontierId,
            WallToWallClearanceUnits: spec.MeasuredWallToWallUnits,
            EffectiveBodyClearanceUnits: spec.EffectiveBodyClearanceUnits,
            RequiresCorridorToken: true);
    }

    public bool IsCertifiedForwardEdge(int sourceAreaId, int destinationAreaId, out string frontierId)
    {
        if (ForwardCertifiedEdges.TryGetValue((sourceAreaId, destinationAreaId), out var spec))
        {
            frontierId = spec.FrontierId;
            return true;
        }
        frontierId = string.Empty;
        return false;
    }

    /// <summary>
    /// Garante exclusividade de 1 bot por vez no gargalo B Apps (Item 5: proibicao de passagem simultanea,
    /// ultrapassagem ou sentidos opostos).
    /// </summary>
    public bool TryAcquireCorridorToken(string frontierId, int botSlot, int tick)
    {
        if (string.IsNullOrWhiteSpace(frontierId) || botSlot < 0) return false;
        if (_activeCorridorTokens.TryGetValue(frontierId, out var holder))
        {
            return holder.BotSlot == botSlot;
        }
        return _activeCorridorTokens.TryAdd(frontierId, (botSlot, tick));
    }

    public bool ReleaseCorridorToken(string frontierId, int botSlot)
    {
        if (string.IsNullOrWhiteSpace(frontierId)) return false;
        if (_activeCorridorTokens.TryGetValue(frontierId, out var holder) && holder.BotSlot == botSlot)
        {
            return _activeCorridorTokens.TryRemove(frontierId, out _);
        }
        return false;
    }

    public void ReleaseTokensForSlot(int botSlot)
    {
        foreach (var kv in _activeCorridorTokens)
        {
            if (kv.Value.BotSlot == botSlot)
            {
                _activeCorridorTokens.TryRemove(kv.Key, out _);
            }
        }
    }

    public void ReleaseAllTokens() => _activeCorridorTokens.Clear();

    public int ActiveTokenCount => _activeCorridorTokens.Count;

    private static PortalOverrideDecision Reject(string reason) =>
        new(false, reason, string.Empty, 0.0, 0.0, false);
}
