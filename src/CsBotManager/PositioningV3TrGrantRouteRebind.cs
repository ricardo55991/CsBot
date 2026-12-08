using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

public sealed record TrRouteRebindAudit(
    float[] StartPosition, int StartNavArea, double? CurrentDistance, double? PredictedDistance,
    double? BacktrackDelta, bool AheadInCorridor, string Decision,
    object OriginalRoute, object? SelectedRoute, IReadOnlyList<string> Attempts);

public static partial class PreparedNeuralRouteBuilder
{
    public const string RebindNotCertified = "TR_ROUTE_REBIND_NOT_CERTIFIED";
    public const string RebindBudgetExceeded = "TR_ROUTE_REBIND_BUDGET_EXCEEDED";
    public const string EntryApproachExceeded = "TR_ENTRY_APPROACH_EXCEEDED";
    public const string UnhomologatedStepUpRoute = "TR_UNHOMOLOGATED_STEP_UP_ROUTE";
    public const double MaxHomologatedTrEntryPhysicalUnits = 550.0;
    public const double MaxHomologatedTrEntryNavUnits = 650.0;
    private const double MaterialBacktrackUnits = 96.0;

    // Shared by Shadow and authority. A selected route is still subject to all normal TR admission gates.
    public static PreparedNeuralRoute? ResolveTrGrantRoute(
        PreparedNeuralRoute original, NavMeshGraph nav, float x, float y, float z,
        double availableMs, out TrRouteRebindAudit audit)
    {
        var start = nav.ProjectPoint(x, y, z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var first = original.Waypoints[0];
        var target = original.Waypoints[^1];
        var blocked = original.BlockedAreasSet;
        double? current = Distance(x, y, z);
        double? predicted = Distance(first.X, first.Y, first.Z);
        double? delta = predicted - current;
        bool ahead = IsAheadOfCheckpoint(original.TransitionWaypoints[0], start, x, y, z);
        if (!ahead && start.IsValid && delta > 0)
        {
            var from = Project(first);
            var to = Project(original.Waypoints[1]);
            var path = nav.FindShortestAreaPath(from.AreaId, to.AreaId, blocked);
            ahead = from.IsValid && to.IsValid && path.Connected
                && start.AreaId != from.AreaId && path.AreaPath.Contains(start.AreaId);
        }

        var attempts = new List<string>();
        PreparedNeuralRoute? chosen = original;
        string decision = "ORIGINAL_ROUTE";
        if (!start.IsValid || current is null || predicted is null)
        {
            chosen = null;
            decision = RebindNotCertified;
            attempts.Add("START_OR_DISTANCE_UNOBSERVABLE");
        }
        else if (delta >= MaterialBacktrackUnits || ahead)
        {
            var template = new CanonicalTemplate
            {
                RouteId = original.RouteId,
                RouteVersion = original.RouteVersion,
                TargetSpotId = original.TargetSpotId,
                TargetSector = original.TargetSector,
                AllowedCorridor = original.AllowedCorridor,
                ForbiddenCorridors = original.ForbiddenCorridors,
                Waypoints = original.Waypoints,
                TransitionWaypoints = original.TransitionWaypoints,
                BlockedAreasSet = blocked,
                BlockedAreas = original.BlockedAreas,
                BlockedEdges = original.BlockedEdges,
                WeaponReadyWaypoint = original.WeaponReadyWaypoint,
                FirstThreatLine = original.FirstThreatLine,
                FirstPreaimTarget = original.FirstPreaimTarget,
                ConflictGroup = original.ConflictGroup,
                FinalSegmentStatus = original.FinalSegmentStatus,
                FinalSegmentReason = original.FinalSegmentReason,
            };
            bool budgetExceeded = false;
            var end = Project(target);
            TryBuildForwardSuffixTrRoute(template, x, y, z, nav, original.DirectSegmentDistance,
                start.AreaId, end.AreaId, out chosen, out _,
                (k, entry) => ValidateAlternative(k, entry),
                availableMs, (k, reason) =>
                {
                    attempts.Add($"suffix_{k}:{reason}");
                    budgetExceeded |= reason == RebindBudgetExceeded;
                });
            if (chosen != null && (chosen.CandidateRouteSha256 == original.CandidateRouteSha256
                || chosen.WaypointSequenceSha256 == original.WaypointSequenceSha256))
            {
                attempts.Add("ORIGINAL_ROUTE_IDENTITY_REUSED");
                chosen = null;
            }
            decision = chosen != null ? "CERTIFIED_ROUTE_REBOUND"
                : budgetExceeded ? RebindBudgetExceeded : RebindNotCertified;
        }
        audit = new TrRouteRebindAudit(new[] { x, y, z }, start.AreaId, current, predicted, delta, ahead, decision,
            Describe(original), chosen == original || chosen == null ? null : Describe(chosen), attempts);
        return chosen;

        double? Distance(float fromX, float fromY, float fromZ)
        {
            double? distance = nav.GetNavDistance(fromX, fromY, fromZ, target.X, target.Y, target.Z,
                PositioningV3SegmentCertifier.WaypointSnapUnits, blocked);
            return distance is double value && double.IsFinite(value) ? value : null;
        }

        NavMeshProjectionResult Project(RouteWaypoint wp) => nav.ProjectPoint(
            wp.X, wp.Y, wp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);

        bool ValidateAlternative(int k, GrantEntrySegmentCertification entry)
        {
            if (k == 0 || original.TransitionWaypoints.Take(k).Any(w => !IsPastPlainCheckpoint(w, start, x, y, z)))
                return Reject(k, "MANDATORY_PREFIX_NOT_PROVEN");

            if (entry.GrantAreaId != start.AreaId || !CertifiedPath(entry.AreaPath))
                return Reject(k, "ENTRY_EDGE_OR_PORTAL_UNCERTIFIED");

            double length = Math.Max(entry.PhysicalDistance, entry.NavPathLength);
            for (int i = k + 1; i < original.Waypoints.Count; i++)
            {
                var from = Project(original.Waypoints[i - 1]);
                var to = Project(original.Waypoints[i]);
                var path = nav.FindShortestAreaPath(from.AreaId, to.AreaId, blocked);
                if (!from.IsValid || !to.IsValid || !path.Connected || !CertifiedPath(path.AreaPath))
                    return Reject(k, "SEGMENT_EDGE_OR_PORTAL_UNCERTIFIED");
                length += Math.Max(path.PathLength, Dist3(from.ProjectedX, from.ProjectedY, from.ProjectedZ,
                    to.ProjectedX, to.ProjectedY, to.ProjectedZ));
            }

            double? remaining = Distance(original.Waypoints[k].X, original.Waypoints[k].Y, original.Waypoints[k].Z);
            if (remaining == null || remaining - current >= MaterialBacktrackUnits
                || !double.IsFinite(length) || current is not double shortest || shortest <= 0.0
                || length / shortest > PositioningV3CtSingleGateEvaluator.MaxMeanDetour)
                return Reject(k, "REBIND_DETOUR_OR_BACKTRACK");
            attempts.Add($"suffix_{k}:CERTIFIED_GEOMETRY");
            return true;
        }

        bool CertifiedPath(int[] path)
        {
            if (path.Length == 0 || path.Any(blocked.Contains) || UsesAnyInvalidEdge(path))
                return false;
            for (int i = 1; i < path.Length; i++)
            {
                if (original.BlockedEdges.Contains($"{path[i - 1]}->{path[i]}", StringComparer.Ordinal)
                    || !nav.IsTraversableDirectedEdge(path[i - 1], path[i])
                    || nav.GetPortalWidth(path[i - 1], path[i]) < PositioningV3SegmentCertifier.MinPortalWidthUnits)
                    return false;
            }
            return true;
        }

        bool Reject(int index, string reason)
        {
            attempts.Add($"suffix_{index}:{reason}");
            return false;
        }

        object Describe(PreparedNeuralRoute route) => new
        {
            route.RouteId,
            route.RouteVersion,
            RouteHash = route.CandidateRouteSha256,
            WaypointHash = route.WaypointSequenceSha256,
            route.TargetSpotId,
            route.TargetSector,
            route.GrantStartAreaId,
            route.GrantStartPositionQuantized,
            route.Waypoints,
            route.EntryWaypointSequence,
            Transitions = route.TransitionWaypoints.Select(w => new {
                Mandatory = true, PortalAreaId = w.NavMeshArea, Transition = w,
                SatisfiedAtGrant = IsPastPlainCheckpoint(w, start, x, y, z)
            }).ToArray(),
            route.BlockedAreas,
            route.BlockedEdges,
            Entry = new
            {
                route.EntryCertification.Executable,
                route.EntryCertification.Summary,
                route.EntryCertification.AreaPath,
                Portals = Portals(route.EntryCertification.AreaPath),
                route.EntryCertification.PhysicalDistance,
                route.EntryCertification.NavPathLength,
                route.EntryCertification.NavDetourRatio,
                route.EntryCertification.BlockedEdges,
                route.EntryCertification.ForbiddenAreasHit,
            },
            Certificate = new
            {
                route.RouteCertificationSummary,
                route.SegmentCertification.AllCertified,
                route.SegmentCertification.FinalSegmentCertified,
                Segments = route.SegmentCertification.Segments.Select(s => new
                {
                    s.FromArea, s.ToArea, s.Certified, s.EdgesValidated, s.EdgeFailures, s.FailureReason,
                    Portals = Portals(nav.FindShortestAreaPath(s.FromArea, s.ToArea, route.BlockedAreasSet).AreaPath)
                }).ToArray(),
            },
            route.ExpectedDistance,
            route.TotalExpectedRouteDurationMs,
            AvailableBudgetMs = availableMs,
            BudgetMarginMs = FiniteTelemetryNumber.NormalizeDouble(
                PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(route.TotalExpectedRouteDurationMs, availableMs)),
        };

        object[] Portals(int[] path) => path.Skip(1).Select((to, index) => (object)new
        {
            FromArea = path[index], ToArea = to, EdgeId = $"{path[index]}->{to}",
            Width = FiniteTelemetryNumber.NormalizeDouble(nav.GetPortalWidth(path[index], to)),
        }).ToArray();
    }

    // Only a plain checkpoint can be discharged by a geometric observation. An action,
    // strict portal, or floor transition always remains an explicit execution step.
    internal static bool IsPastPlainCheckpoint(
        RouteTransitionWaypoint step, NavMeshProjectionResult start, float x, float y, float z)
        => step.TransitionType == TransitionWaypointType.FLAT_PORTAL
            && step.MovementAction == TransitionMovementAction.NONE
            && !step.UseExactPortalSteering && !step.AllowJumpPulse && !step.RequireCrouch
            && IsAheadOfCheckpoint(step, start, x, y, z);

    private static bool IsAheadOfCheckpoint(
        RouteTransitionWaypoint step, NavMeshProjectionResult start, float x, float y, float z)
    {
        if (!start.IsValid || step.NavMeshArea != start.AreaId
            || Math.Abs(start.ProjectedZ - z) > 28.0 || Math.Abs(step.Z - z) > 28.0)
            return false;
        double dx = x - step.X, dy = y - step.Y;
        double direction = Math.Sqrt(step.ApproachDirX * step.ApproachDirX + step.ApproachDirY * step.ApproachDirY);
        if (direction <= 0.0 || dx * dx + dy * dy > step.ExitRadius * step.ExitRadius)
            return false;
        double forward = (dx * step.ApproachDirX + dy * step.ApproachDirY) / direction;
        double lateral = Math.Abs(dx * step.ApproachDirY - dy * step.ApproachDirX) / direction;
        return forward >= step.MinimumForwardProgress && lateral <= step.MaximumLateralError;
    }

    /// <summary>
    /// Marco 2B.10.24J: valida o escopo homologado de execucao em runtime do TR_SINGLE
    /// (aplicado identicamente em Shadow e Authority apos ResolveTrGrantRoute, preservando
    /// integralmente o catalogo estatico TryBuildTrCandidateRoute e o rebind fail-closed 24F).
    /// </summary>
    public static bool ValidateTrSingleRuntimeRouteScope(
        PreparedNeuralRoute? route,
        out string rejectionReason)
    {
        if (route == null || !route.IsValidForBinding || route.EntryCertification is not { Executable: true } entry)
        {
            rejectionReason = RebindNotCertified;
            return false;
        }

        if (!double.IsFinite(entry.PhysicalDistance)
            || !double.IsFinite(entry.NavPathLength)
            || entry.PhysicalDistance < 0.0
            || entry.NavPathLength < 0.0
            || entry.PhysicalDistance > MaxHomologatedTrEntryPhysicalUnits
            || entry.NavPathLength > MaxHomologatedTrEntryNavUnits)
        {
            rejectionReason = EntryApproachExceeded;
            return false;
        }

        if (!route.SameAreaDirectRoute
            && route.TransitionWaypoints != null
            && route.TransitionWaypoints.Any(tw => tw.TransitionType == TransitionWaypointType.STEP_UP))
        {
            rejectionReason = UnhomologatedStepUpRoute;
            return false;
        }

        rejectionReason = string.Empty;
        return true;
    }
}
