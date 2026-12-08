using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public sealed partial class PositioningV3TrSingleAuthority2B1019Tests
{
    private const int RebindArea = 800001;

    private static (NavMeshGraph Nav, PreparedNeuralRoute Route) MakeRebindFixture(
        TransitionWaypointType firstType = TransitionWaypointType.FLAT_PORTAL,
        bool forbidden = false, bool invalidEdge = false)
    {
        var dto = new NavMeshGraphFileDto
        {
            Areas = new()
            {
                MakeArea(RebindArea, -128, invalidEdge ? 50 : 256, invalidEdge ? new[] { RebindArea + 1 } : Array.Empty<int>()),
            }
        };
        if (invalidEdge)
            dto.Areas.Add(MakeArea(RebindArea + 1, 50, 256, new[] { RebindArea }));
        var nav = (NavMeshGraph)Activator.CreateInstance(typeof(NavMeshGraph), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: new object[] { dto }, culture: null)!;
        var transitions = new[]
        {
            new RouteTransitionWaypoint { Name = "prefix", X = 0, NavMeshArea = RebindArea, TransitionType = firstType },
            new RouteTransitionWaypoint { Name = "next", X = 75, NavMeshArea = invalidEdge ? RebindArea + 1 : RebindArea },
            new RouteTransitionWaypoint { Name = TrBAppsHouseId, X = 125, NavMeshArea = invalidEdge ? RebindArea + 1 : RebindArea, TransitionType = TransitionWaypointType.SITE_ENTRY },
        };
        var route = new PreparedNeuralRoute
        {
            RouteId = "fixture_original", TargetSpotId = TrBAppsHouseId, TargetSector = "B",
            Waypoints = transitions.Select(w => w.ToRouteWaypoint()).ToArray(),
            TransitionWaypoints = transitions,
            WaypointSequenceSha256 = new string('a', 64),
            CandidateRouteSha256 = new string('b', 64),
            BlockedAreas = forbidden ? new[] { RebindArea } : Array.Empty<int>(),
            BlockedAreasSet = forbidden ? new HashSet<int> { RebindArea } : new(),
            BlockedEdges = invalidEdge ? new[] { $"{RebindArea}->{RebindArea + 1}" } : Array.Empty<string>(),
            SegmentCertification = new() { AllCertified = true, FinalSegmentCertified = true },
        };
        return (nav, route);

        static NavMeshAreaDto MakeArea(int id, float left, float right, int[] edges) => new()
        {
            AreaId = id,
            Centroid = new[] { (left + right) / 2f, 0f, 0f },
            Corners = new[] { new[] { left, -64f, 0f }, new[] { right, -64f, 0f },
                new[] { right, 64f, 0f }, new[] { left, 64f, 0f } },
            Connections = edges,
        };
    }

    private static PreparedNeuralRoute CertifiedFixture()
    {
        var (nav, original) = MakeRebindFixture();
        return Assert.IsType<PreparedNeuralRoute>(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(
            original, nav, 20, 0, 0, 18000, out _));
    }

    [Fact] public void BacktrackTriggersCertifiedRebind()
    {
        var (nav, original) = MakeRebindFixture();
        Assert.NotNull(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original, nav, 20, 0, 0, 18000, out var audit));
        Assert.Equal("CERTIFIED_ROUTE_REBOUND", audit.Decision);
        Assert.True(audit.AheadInCorridor);
    }

    [Fact] public void ForwardRouteDoesNotTriggerRebind()
    {
        var (nav, original) = MakeRebindFixture();
        Assert.Same(original, PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original, nav, -20, 0, 0, 18000, out var audit));
        Assert.Equal("ORIGINAL_ROUTE", audit.Decision);
    }

    [Fact] public void RebindUsesCurrentNavArea() => Assert.Equal(RebindArea, CertifiedFixture().EntryCertification.GrantAreaId);
    [Fact] public void RebindCreatesNewRouteHash()
    {
        var route = CertifiedFixture();
        Assert.NotEqual("fixture_original", route.RouteId);
        Assert.NotEqual(MakeRebindFixture().Route.CandidateRouteSha256, route.CandidateRouteSha256);
        Assert.True(DiagnosticRouteParity.Evaluate(route, CertifiedFixture()).RouteParity);
    }
    [Fact] public void OldHashCannotBeReused() =>
        Assert.False(DiagnosticRouteParity.Evaluate(MakeRebindFixture().Route, CertifiedFixture()).RouteParity);

    [Fact] public void MandatoryPortalCannotBeSkipped()
    {
        var (nav, route) = MakeRebindFixture(TransitionWaypointType.STEP_UP);
        Assert.Null(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(route, nav, 105, 0, 0, 18000, out var audit));
        Assert.Equal(PreparedNeuralRouteBuilder.RebindNotCertified, audit.Decision);
    }

    [Fact] public void EntryMustBeRecertified()
    {
        var route = CertifiedFixture();
        Assert.True(route.EntryCertification.Executable);
        Assert.Equal(route.RouteId, route.EntryCertification.RouteId);
        Assert.Equal(20f, route.EntryCertification.GrantPosition[0]);
    }

    [Fact] public void ForbiddenAreaStillRejects()
    {
        var (nav, route) = MakeRebindFixture(forbidden: true);
        Assert.Null(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(route, nav, 105, 0, 0, 18000, out _));
    }

    [Fact] public void InvalidEdgeStillRejects()
    {
        var (nav, route) = MakeRebindFixture(invalidEdge: true);
        Assert.Null(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(route, nav, 20, 0, 0, 18000, out _));
    }

    [Fact] public void BudgetExceededRejectsBeforeGrant()
    {
        var (nav, route) = MakeRebindFixture();
        Assert.Null(PreparedNeuralRouteBuilder.ResolveTrGrantRoute(route, nav, 20, 0, 0, 1, out var audit));
        Assert.Equal(PreparedNeuralRouteBuilder.RebindBudgetExceeded, audit.Decision);
    }

    private static (PositioningV3TrSingleAuthorityCoordinator Coord, FakeTrAuthorityHandoffBackend Backend,
        TrSingleHandoffTransaction Tx) RunRebindGrant(bool certified, string team = "TR")
    {
        var (nav, original) = MakeRebindFixture();
        var route = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original, nav, 20, 0, 0, certified ? 18000 : 1, out var audit);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend { ObservedScope = coord.SpotReservations };
        var pred = MakeStrongTrPred();
        var obj = MakeSafeObjectiveSnapshot(123, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route ?? original, obj, pred, 123, 1, 2) with { RouteRebind = audit };
        var tx = coord.TryExecuteTransactionalGrant(
            team, snap, pred, MakeTrRerank(pred), obj, MakeSafeRedirect(true), MakeFallbackSnapshot(),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, 20, 0, 0, backend);
        return (coord, backend, tx);
    }

    [Fact] public void FailedRebindCreatesNoLease()
    {
        var result = RunRebindGrant(false);
        Assert.Empty(result.Backend.CallLog);
        Assert.Equal(PreparedNeuralRouteBuilder.RebindBudgetExceeded, result.Tx.FailureReason);
    }

    [Fact] public void FailedRebindCreatesNoReservation() => Assert.Equal(0, RunRebindGrant(false).Coord.LiveReservationCount(123));
    [Fact] public void CertifiedRebindMayReceiveGrant() => Assert.Equal(AuthorityHandoffState.COMMITTED, RunRebindGrant(true).Tx.State);

    [Fact] public void DwellDoesNotInflateOfficialDetour()
    {
        var session = new ActiveCanarySession { TraveledDistance = 200 };
        session.RecordTrArrivalMovement();
        session.TraveledDistance = 280;
        session.DwellCompleted = true;
        Assert.Equal(1.0, session.GetTrOfficialDetour(200));
    }

    [Fact] public void TotalMovementStillIncludesDwell()
    {
        var session = new ActiveCanarySession { TraveledDistance = 200 };
        session.RecordTrArrivalMovement();
        session.TraveledDistance = 240;
        session.ResetTrArrivalMovement();
        session.TraveledDistance = 260;
        session.RecordTrArrivalMovement();
        session.TraveledDistance = 280;
        Assert.Equal(280.0, session.TraveledDistance);
        Assert.Equal(260.0, session.TraveledAtArrival);
        Assert.Equal(20.0, session.MovementDuringDwell);
        Assert.Equal(1, session.DwellResetCount);
    }

    [Fact] public void RecoveryR24BehaviorRemainsUnchanged()
    {
        var session = new ActiveCanarySession { RecoveryActive = true, LocalRecoveryState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE };
        session.RecordTrArrivalMovement();
        session.ResetTrArrivalMovement();
        Assert.True(session.RecoveryActive);
        Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, session.LocalRecoveryState);
        new PositioningV3LocalRecovery2B1017_3Tests().RecoveryNodeReachedIsNotRecoveryCompleted();
    }

    [Fact] public void CarrierFixRemainsActive() =>
        new PositioningV3TrTeamDistributionStaleFix2B1024BTests().StaleStaticStagingSpotFarFromCarrierDoesNotFalselyBlock();

    [Fact] public void NavMeshZFixRemainsActive() =>
        new GeometricTransitionWaypointProgress2B1024DTests().RampWaypointAdvancesWhenBotMatchesProjectedNavMeshGroundZ();

    [Fact] public void CtRemainsUnchanged()
    {
        var result = RunRebindGrant(true, "CT");
        Assert.Equal("CT_FORBIDDEN_IN_TR_SINGLE", result.Tx.FailureReason);
        Assert.Empty(result.Backend.CallLog);
    }

    [Fact] public void UnknownClassificationIsZero()
    {
        var (nav, original) = MakeRebindFixture();
        _ = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original, nav, 20, 0, 0, 18000, out var audit);
        var document = JsonSerializer.Serialize(audit);
        Assert.DoesNotContain("UNKNOWN", audit.Decision);
        Assert.DoesNotContain("NaN", document);
        Assert.DoesNotContain("Infinity", document);
    }
}
