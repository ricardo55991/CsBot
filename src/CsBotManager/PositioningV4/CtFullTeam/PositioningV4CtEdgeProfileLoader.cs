using System.Text.Json;
using System.Text.Json.Serialization;
using CsBotManager.Domain.Maps;
using CsBotManager.Serialization;

namespace CsBotManager.PositioningV4.CtFullTeam;

public sealed class CtV4TraversalProfileDocument
{
    [JsonPropertyName("schema")]
    public string Schema { get; set; } = string.Empty;

    [JsonPropertyName("map_id")]
    public string MapId { get; set; } = string.Empty;

    [JsonPropertyName("nav_mesh_sha256")]
    public string NavMeshSha256 { get; set; } = string.Empty;

    [JsonPropertyName("evidence_digest")]
    public string EvidenceDigest { get; set; } = string.Empty;

    [JsonPropertyName("profile_version")]
    public string ProfileVersion { get; set; } = "r2_v1";

    [JsonPropertyName("forbidden_areas")]
    public List<int> ForbiddenAreas { get; set; } = new();

    [JsonPropertyName("edge_profiles")]
    public List<CtV4EdgeProfileDto> EdgeProfiles { get; set; } = new();

    [JsonPropertyName("portal_chains")]
    public List<CtV4PortalChainDto> PortalChains { get; set; } = new();
}

public sealed class CtV4Vec3Dto
{
    [JsonPropertyName("x")]
    public float X { get; set; }

    [JsonPropertyName("y")]
    public float Y { get; set; }

    [JsonPropertyName("z")]
    public float Z { get; set; }

    public CtVec3 ToVec3() => new(X, Y, Z);
}

public sealed class CtV4Vec2Dto
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }
}

public sealed class CtV4EdgeProfileDto
{
    [JsonPropertyName("source_area_id")]
    public int SourceAreaId { get; set; }

    [JsonPropertyName("destination_area_id")]
    public int DestinationAreaId { get; set; }

    [JsonPropertyName("route_family")]
    public string RouteFamily { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("semantic_class")]
    public string SemanticClass { get; set; } = string.Empty;

    [JsonPropertyName("entry_target")]
    public CtV4Vec3Dto EntryTarget { get; set; } = new();

    [JsonPropertyName("alignment_target")]
    public CtV4Vec3Dto AlignmentTarget { get; set; } = new();

    [JsonPropertyName("crossing_target")]
    public CtV4Vec3Dto CrossingTarget { get; set; } = new();

    [JsonPropertyName("exit_target")]
    public CtV4Vec3Dto ExitTarget { get; set; } = new();

    [JsonPropertyName("allowed_lateral_min_u")]
    public double AllowedLateralMinU { get; set; }

    [JsonPropertyName("allowed_lateral_max_u")]
    public double AllowedLateralMaxU { get; set; }

    [JsonPropertyName("min_signed_crossing_u")]
    public double MinSignedCrossingU { get; set; }

    [JsonPropertyName("max_z_delta_u")]
    public double MaxZDeltaU { get; set; } = 18.0;

    [JsonPropertyName("min_clearance_u")]
    public double MinClearanceU { get; set; } = 24.0;

    [JsonPropertyName("steering_fallback_policy")]
    public string SteeringFallbackPolicy { get; set; } = "LOCAL_RECOVERY_7_STEP_FAIL_CLOSED";

    [JsonPropertyName("local_timeout_ms")]
    public int LocalTimeoutMs { get; set; }

    [JsonPropertyName("recovery_point")]
    public CtV4Vec3Dto RecoveryPoint { get; set; } = new();

    [JsonPropertyName("evidence_origin")]
    public string EvidenceOrigin { get; set; } = "PHYSICAL_PROBE_REAL";

    [JsonPropertyName("probe_trials")]
    public int ProbeTrials { get; set; }

    [JsonPropertyName("probe_success_rate")]
    public double ProbeSuccessRate { get; set; }

    [JsonPropertyName("crossing_lateral_min_u")]
    public double CrossingLateralMinU { get; set; } = -20.0;

    [JsonPropertyName("crossing_lateral_max_u")]
    public double CrossingLateralMaxU { get; set; } = 20.0;

    [JsonPropertyName("exit_corridor_min_u")]
    public double ExitCorridorMinU { get; set; } = -36.0;

    [JsonPropertyName("exit_corridor_max_u")]
    public double ExitCorridorMaxU { get; set; } = 36.0;

    [JsonPropertyName("min_longitudinal_exit_progress_u")]
    public double MinLongitudinalExitProgressU { get; set; } = 12.0;

    [JsonPropertyName("max_allowed_backtrack_u")]
    public double MaxAllowedBacktrackU { get; set; } = 18.0;
}

public sealed class CtV4PortalChainRecoveryDto
{
    [JsonPropertyName("persistent_step_hold_ticks")]
    public int PersistentStepHoldTicks { get; set; }

    [JsonPropertyName("max_recovery_steps")]
    public int MaxRecoverySteps { get; set; }

    [JsonPropertyName("net_forward_progress_window_ticks")]
    public int NetForwardProgressWindowTicks { get; set; }

    [JsonPropertyName("min_net_forward_progress_u")]
    public double MinNetForwardProgressU { get; set; }

    [JsonPropertyName("min_anchor_distance_reduction_u")]
    public double MinAnchorDistanceReductionU { get; set; }

    [JsonPropertyName("max_off_chain_area_switches")]
    public int MaxOffChainAreaSwitches { get; set; }

    [JsonPropertyName("terminal_action_on_budget_exhausted")]
    public string TerminalActionOnBudgetExhausted { get; set; } = "EDGE_FAILED";
}

public sealed class CtV4PortalChainConfirmationDto
{
    [JsonPropertyName("require_portal_plane_crossed")]
    public bool RequirePortalPlaneCrossed { get; set; }

    [JsonPropertyName("require_signed_progress")]
    public bool RequireSignedProgress { get; set; }

    [JsonPropertyName("require_lateral_corridor")]
    public bool RequireLateralCorridor { get; set; }

    [JsonPropertyName("require_current_area_equals_anchor_exit")]
    public bool RequireCurrentAreaEqualsAnchorExit { get; set; }

    [JsonPropertyName("require_zero_backtrack")]
    public bool RequireZeroBacktrack { get; set; }

    [JsonPropertyName("allow_unobserved_sliver_transit_ticks")]
    public bool AllowUnobservedSliverTransitTicks { get; set; }

    [JsonPropertyName("forbid_distance_only_confirmation")]
    public bool ForbidDistanceOnlyConfirmation { get; set; }
}

public sealed class CtV4PortalChainDto
{
    [JsonPropertyName("route_family")]
    public string RouteFamily { get; set; } = string.Empty;

    [JsonPropertyName("profile_version")]
    public string ProfileVersion { get; set; } = string.Empty;

    [JsonPropertyName("entry_area")]
    public int EntryArea { get; set; }

    [JsonPropertyName("ordered_transit_areas")]
    public List<int> OrderedTransitAreas { get; set; } = new();

    [JsonPropertyName("anchor_exit_area")]
    public int AnchorExitArea { get; set; }

    [JsonPropertyName("anchor_exit_role")]
    public string AnchorExitRole { get; set; } = string.Empty;

    [JsonPropertyName("explicit_area_roles")]
    public Dictionary<string, string> ExplicitAreaRoles { get; set; } = new();

    [JsonPropertyName("alignment_target")]
    public CtV4Vec3Dto AlignmentTarget { get; set; } = new();

    [JsonPropertyName("crossing_targets")]
    public List<CtV4Vec3Dto> CrossingTargets { get; set; } = new();

    [JsonPropertyName("exit_target")]
    public CtV4Vec3Dto ExitTarget { get; set; } = new();

    [JsonPropertyName("portal_plane_min_signed_progress_u")]
    public double PortalPlaneMinSignedProgressU { get; set; } = 18.0;

    [JsonPropertyName("lateral_corridor_min_u")]
    public double LateralCorridorMinU { get; set; } = -36.0;

    [JsonPropertyName("lateral_corridor_max_u")]
    public double LateralCorridorMaxU { get; set; } = 36.0;

    [JsonPropertyName("min_forward_progress_u")]
    public double MinForwardProgressU { get; set; } = 18.0;

    [JsonPropertyName("max_backtrack_u")]
    public double MaxBacktrackU { get; set; } = 18.0;

    [JsonPropertyName("local_timeout_ms")]
    public int LocalTimeoutMs { get; set; } = 2500;

    [JsonPropertyName("anchor_polygon_2d")]
    public List<CtV4Vec2Dto> AnchorPolygon2D { get; set; } = new();

    [JsonPropertyName("recovery_policy")]
    public CtV4PortalChainRecoveryDto RecoveryPolicy { get; set; } = new();

    [JsonPropertyName("confirmation_policy")]
    public CtV4PortalChainConfirmationDto ConfirmationPolicy { get; set; } = new();
}

/// <summary>
/// Carregador JSON fail-closed para perfis de travessia CT V4 por mapa (MAP-07).
/// Valida schema, map_id, nav_mesh_sha256, evidence_digest e enums antes de construir o registro.
/// </summary>
public static class PositioningV4CtEdgeProfileLoader
{
    public const string ExpectedSchema = "csbot_ct_v4_traversal_profiles_v1";

    public static string BuildFileName(string mapName) =>
        $"{NavGraphFileLocator.NormalizeMapName(mapName)}_ct_v4_traversal_profiles.json";

    public static bool TryLoadFromFile(
        string filePath,
        string expectedMapId,
        string? expectedNavMeshSha256,
        string? expectedEvidenceDigest,
        out PositioningV4CtEdgeProfileRegistry? registry,
        out string errorReason)
    {
        registry = null;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errorReason = "FILE_NOT_FOUND";
            return false;
        }

        try
        {
            string json = File.ReadAllText(filePath);
            return TryLoadFromJson(json, expectedMapId, expectedNavMeshSha256, expectedEvidenceDigest, out registry, out errorReason);
        }
        catch (Exception ex)
        {
            errorReason = $"IO_OR_PARSE_ERROR:{ex.Message}";
            return false;
        }
    }

    public static bool TryLoadFromJson(
        string json,
        string expectedMapId,
        string? expectedNavMeshSha256,
        string? expectedEvidenceDigest,
        out PositioningV4CtEdgeProfileRegistry? registry,
        out string errorReason)
    {
        registry = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            errorReason = "EMPTY_JSON";
            return false;
        }

        CtV4TraversalProfileDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<CtV4TraversalProfileDocument>(json, CsBotJsonOptions.CaseInsensitive);
        }
        catch (Exception ex)
        {
            errorReason = $"JSON_DESERIALIZE_ERROR:{ex.Message}";
            return false;
        }

        if (doc == null || !string.Equals(doc.Schema, ExpectedSchema, StringComparison.Ordinal))
        {
            errorReason = "INVALID_SCHEMA";
            return false;
        }

        if (string.IsNullOrWhiteSpace(doc.MapId) ||
            !string.Equals(doc.MapId.Trim(), NavGraphFileLocator.NormalizeMapName(expectedMapId), StringComparison.OrdinalIgnoreCase))
        {
            errorReason = "MAP_ID_MISMATCH";
            return false;
        }

        if (string.IsNullOrWhiteSpace(doc.NavMeshSha256) ||
            (expectedNavMeshSha256 != null && !string.Equals(doc.NavMeshSha256, expectedNavMeshSha256, StringComparison.OrdinalIgnoreCase)))
        {
            errorReason = "NAVMESH_SHA256_MISMATCH";
            return false;
        }

        if (string.IsNullOrWhiteSpace(doc.EvidenceDigest) ||
            (expectedEvidenceDigest != null && !string.Equals(doc.EvidenceDigest, expectedEvidenceDigest, StringComparison.OrdinalIgnoreCase)))
        {
            errorReason = "EVIDENCE_DIGEST_MISMATCH";
            return false;
        }

        var profiles = new List<PositioningV4CtEdgeTraversalProfile>(doc.EdgeProfiles.Count);
        foreach (var dto in doc.EdgeProfiles)
        {
            if (!Enum.TryParse<CtEdgeTraversalProfileKind>(dto.Kind, ignoreCase: false, out var kind) ||
                !Enum.TryParse<CtEdgeSemanticClass>(dto.SemanticClass, ignoreCase: false, out var sem))
            {
                errorReason = $"INVALID_EDGE_ENUM:{dto.SourceAreaId}->{dto.DestinationAreaId}";
                return false;
            }

            string digest = CtEdgeProfileKey.ComputeEdgeDigest(
                doc.MapId, doc.NavMeshSha256, dto.SourceAreaId, dto.DestinationAreaId, true, dto.RouteFamily);
            var key = new CtEdgeProfileKey(
                doc.MapId, doc.NavMeshSha256, dto.SourceAreaId, dto.DestinationAreaId,
                true, digest, dto.RouteFamily, doc.ProfileVersion, doc.EvidenceDigest);

            profiles.Add(new PositioningV4CtEdgeTraversalProfile(
                key, kind, sem,
                dto.EntryTarget.ToVec3(), dto.AlignmentTarget.ToVec3(), dto.CrossingTarget.ToVec3(), dto.ExitTarget.ToVec3(),
                dto.AllowedLateralMinU, dto.AllowedLateralMaxU, dto.MinSignedCrossingU,
                dto.MaxZDeltaU, dto.MinClearanceU, dto.SteeringFallbackPolicy,
                dto.LocalTimeoutMs, dto.RecoveryPoint.ToVec3(), dto.EvidenceOrigin,
                dto.ProbeTrials, dto.ProbeSuccessRate,
                dto.CrossingLateralMinU, dto.CrossingLateralMaxU,
                dto.ExitCorridorMinU, dto.ExitCorridorMaxU,
                dto.MinLongitudinalExitProgressU, dto.MaxAllowedBacktrackU));
        }

        var chains = new List<PositioningV4CtPortalChainProfile>(doc.PortalChains.Count);
        foreach (var cdto in doc.PortalChains)
        {
            if (cdto.CrossingTargets.Count == 0 ||
                !Enum.TryParse<CtNavAreaSemanticRole>(cdto.AnchorExitRole, ignoreCase: false, out var anchorRole))
            {
                errorReason = $"INVALID_PORTAL_CHAIN:{cdto.EntryArea}->{cdto.AnchorExitArea}";
                return false;
            }

            var roles = new Dictionary<int, CtNavAreaSemanticRole>();
            foreach (var kv in cdto.ExplicitAreaRoles)
            {
                if (!int.TryParse(kv.Key, out int areaId) ||
                    !Enum.TryParse<CtNavAreaSemanticRole>(kv.Value, ignoreCase: false, out var role))
                {
                    errorReason = $"INVALID_PORTAL_CHAIN_ROLE:{kv.Key}";
                    return false;
                }
                roles[areaId] = role;
            }

            var align = cdto.AlignmentTarget.ToVec3();
            var exit = cdto.ExitTarget.ToVec3();
            var lastCross = cdto.CrossingTargets[^1].ToVec3();
            double ax = exit.X - align.X;
            double ay = exit.Y - align.Y;
            double alen = Math.Sqrt(ax * ax + ay * ay);
            if (alen < 1e-6)
            {
                errorReason = $"DEGENERATE_PORTAL_CHAIN_AXIS:{cdto.EntryArea}->{cdto.AnchorExitArea}";
                return false;
            }

            double nx = ax / alen;
            double ny = ay / alen;
            string digest = CtEdgeProfileKey.ComputeEdgeDigest(
                doc.MapId, doc.NavMeshSha256, cdto.EntryArea, cdto.AnchorExitArea, true, cdto.RouteFamily);
            var key = new CtEdgeProfileKey(
                doc.MapId, doc.NavMeshSha256, cdto.EntryArea, cdto.AnchorExitArea,
                true, digest, cdto.RouteFamily, cdto.ProfileVersion, doc.EvidenceDigest);

            Func<double, double, bool>? polyValidator = null;
            if (cdto.AnchorPolygon2D.Count >= 3)
            {
                var poly = cdto.AnchorPolygon2D.Select(p => (p.X, p.Y)).ToArray();
                polyValidator = (x, y) => PositioningV4CtPortalChainProfile.IsPointInsidePolygon2D(x, y, poly);
            }

            chains.Add(new PositioningV4CtPortalChainProfile(
                profileKey: key,
                entryArea: cdto.EntryArea,
                orderedTransitAreas: cdto.OrderedTransitAreas,
                anchorExitArea: cdto.AnchorExitArea,
                anchorExitRole: anchorRole,
                explicitAreaRoles: roles,
                alignmentTarget: align,
                crossingTargets: cdto.CrossingTargets.Select(c => c.ToVec3()).ToArray(),
                exitTarget: exit,
                portalPlanes: new[] { new CtPortalPlaneGate(lastCross, nx, ny, cdto.PortalPlaneMinSignedProgressU) },
                lateralCorridors: new CtLateralCorridorBound(cdto.LateralCorridorMinU, cdto.LateralCorridorMaxU),
                minForwardProgress: cdto.MinForwardProgressU,
                maxBacktrack: cdto.MaxBacktrackU,
                localTimeoutMs: cdto.LocalTimeoutMs,
                recoveryPolicy: new CtPortalChainRecoveryPolicy(
                    cdto.RecoveryPolicy.PersistentStepHoldTicks,
                    cdto.RecoveryPolicy.MaxRecoverySteps,
                    cdto.RecoveryPolicy.NetForwardProgressWindowTicks,
                    cdto.RecoveryPolicy.MinNetForwardProgressU,
                    cdto.RecoveryPolicy.MinAnchorDistanceReductionU,
                    cdto.RecoveryPolicy.MaxOffChainAreaSwitches,
                    cdto.RecoveryPolicy.TerminalActionOnBudgetExhausted),
                confirmationPolicy: new CtPortalChainConfirmationPolicy(
                    cdto.ConfirmationPolicy.RequirePortalPlaneCrossed,
                    cdto.ConfirmationPolicy.RequireSignedProgress,
                    cdto.ConfirmationPolicy.RequireLateralCorridor,
                    cdto.ConfirmationPolicy.RequireCurrentAreaEqualsAnchorExit,
                    cdto.ConfirmationPolicy.RequireZeroBacktrack,
                    cdto.ConfirmationPolicy.AllowUnobservedSliverTransitTicks,
                    cdto.ConfirmationPolicy.ForbidDistanceOnlyConfirmation),
                anchorPolygonContainmentValidator: polyValidator));
        }

        registry = new PositioningV4CtEdgeProfileRegistry(
            doc.MapId, doc.NavMeshSha256, doc.EvidenceDigest,
            profiles, doc.ForbiddenAreas, chains);
        errorReason = "OK";
        return true;
    }

    public static string? ResolveFirstExistingPath(string mapName, string? explicitDir = null)
    {
        string fileName = BuildFileName(mapName);
        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            string p1 = Path.Combine(explicitDir, fileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(explicitDir, "MapProfiles", fileName);
            if (File.Exists(p2)) return p2;
        }

        string? regDir = NavGraphFileLocator.RegisteredSearchDirectory;
        if (!string.IsNullOrWhiteSpace(regDir))
        {
            string p1 = Path.Combine(regDir, fileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(regDir, "MapProfiles", fileName);
            if (File.Exists(p2)) return p2;
        }

        string? envDir = Environment.GetEnvironmentVariable(NavGraphFileLocator.MapProfilesDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            string p1 = Path.Combine(envDir, fileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(envDir, "MapProfiles", fileName);
            if (File.Exists(p2)) return p2;
        }

        string? asmDir = null;
        try
        {
            string loc = typeof(PositioningV4CtEdgeProfileLoader).Assembly.Location;
            if (!string.IsNullOrWhiteSpace(loc)) asmDir = Path.GetDirectoryName(loc);
        }
        catch { }

        string? baseDir = AppContext.BaseDirectory;
        var roots = new List<string>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? r in new[] { asmDir, baseDir, Directory.GetCurrentDirectory() })
        {
            if (!string.IsNullOrWhiteSpace(r) && seenRoots.Add(r)) roots.Add(r);
        }

        foreach (string r in roots)
        {
            var dir = new DirectoryInfo(r);
            for (int depth = 0; depth < 7 && dir != null; depth++, dir = dir.Parent)
            {
                string[] candidates =
                {
                    Path.Combine(dir.FullName, "MapProfiles", fileName),
                    Path.Combine(dir.FullName, fileName),
                    Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", fileName),
                    Path.Combine(dir.FullName, "plugins", "CsBotManager", "MapProfiles", fileName),
                    Path.Combine(dir.FullName, "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName),
                    Path.Combine(dir.FullName, "csgo", "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName),
                    Path.Combine(dir.FullName, "game", "csgo", "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", fileName),
                };
                foreach (string c in candidates)
                {
                    if (File.Exists(c)) return c;
                }
            }
        }

        return null;
    }
}
