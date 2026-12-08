using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.17.4 - replay neural diagnostico isolado.
/// Verifica a semantica neural, a proibicao absoluta de lease/grant/Canary,
/// o isolamento por slot/round, o auto-stop e os gates de estagio.
/// </summary>
public sealed class PositioningV3DiagnosticReplay2B1017_4Tests
{
    private const string Spot = "b_short_pillar_bomb_control";
    private const string HalterSpot = "a_triple_box_hold";
    private const float StartX = -1720f, StartY = -1896f, StartZ = -267f;
    private const float TargetX = -350f, TargetY = -1950f, TargetZ = -168f;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static NavMeshGraph? LoadMirageNav()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return File.Exists(path) ? NavMeshGraph.LoadFromFile(path) : null;
    }

    private static DiagnosticReplayConfig EnabledConfig(int slot = 2, int rounds = 1, long firstRound = 0, string spot = Spot) =>
        new() { Enabled = true, Slot = slot, Rounds = rounds, SpotId = spot, FirstRoundId = firstRound };

    private static ActiveCanarySession MakeSession(
        int roundId = 1,
        int slot = 2,
        int waypointCount = 3,
        bool candidateApplied = true,
        bool neural = true)
    {
        var wps = new List<RouteWaypoint>();
        for (int i = 0; i < waypointCount; i++)
        {
            wps.Add(new RouteWaypoint { Name = $"wp{i}", X = StartX + i * 100f, Y = StartY, Z = StartZ });
        }
        var route = new OpeningRouteSuggestion
        {
            RouteId = Spot,
            TargetSpot = Spot,
            TargetSector = "B",
            OrderedWaypoints = wps,
            ExpectedDistance = 1800.0,
            DeadlineSeconds = 18.0,
        };
        return new ActiveCanarySession
        {
            RoundId = roundId,
            RawSlot = slot,
            SessionId = $"r{roundId}_CT_s{slot}_diag",
            Team = "CT",
            Role = "Rotator",
            OriginalDestination = Spot,
            OriginalSector = "B",
            Route = route,
            StartTick = 100,
            WaypointIndex = waypointCount - 1,
            LastX = StartX,
            LastY = StartY,
            LastZ = StartZ,
            PathCreated = true,
            IsNeuralRedirectSession = neural,
            IsDiagnosticNeuralReplay = true,
            CandidateFinalSegmentApplied = candidateApplied,
            RouteCertifiedBySegments = true,
            RequiredDestinationDwellSeconds = 2.5,
        };
    }

    private static void FeedFullPassTicks(PositioningV3DiagnosticReplay replay, ActiveCanarySession session, long roundId = 1L)
    {
        replay.RegisterStart(roundId, session.RawSlot, session);
        session.LastDispatchedWaypointIndex = 0;
        replay.RecordTick(session, roundId, 110, -1200f, -1900f, -168f, 2232, 180.0);
        session.LastDispatchedWaypointIndex = 1;
        replay.RecordTick(session, roundId, 140, -900f, -1920f, -168f, 2231, 190.0);
        session.LastDispatchedWaypointIndex = 2;
        replay.RecordTick(session, roundId, 170, -600f, -1940f, -168f, 1054, 120.0);
    }

    // ---------------------------------------------------------------- 1
    [Fact]
    public void DiagnosticReplayUsesNeuralSessionSemantics()
    {
        var guard = new OpeningRouteCanaryGuard(mode: CanaryTeamMode.CtSingle, navMesh: LoadMirageNav());
        bool started = guard.TryStartCanaryForRound(
            1, 2, "diag", "CT", "Anchor", HalterSpot, "A",
            StartX, StartY, StartZ, TargetX, TargetY, TargetZ, 100,
            isOpeningPhase: true, isBombPlanted: false, hasC4: false,
            isNeuralRedirect: true, diagnosticReplay: true);

        Assert.True(started, "a sessao diagnostica deve iniciar com semantica neural");
        var session = guard.GetSessionForSlot(1, 2);
        Assert.NotNull(session);
        Assert.True(session!.IsNeuralRedirectSession);
        Assert.True(session.IsDiagnosticNeuralReplay);
        Assert.Equal(PositioningV3DiagnosticReplay.RequiredDwellSeconds, session.RequiredDestinationDwellSeconds);
    }

    // ---------------------------------------------------------------- 2
    [Fact]
    public void DiagnosticReplayCannotAcquirePositioningLease()
    {
        var replay = new PositioningV3DiagnosticReplay();
        bool ok = replay.TryLoadFromEnvironment(authorityEnabled: true);
        Assert.False(ok, "replay diagnostico e proibido quando a autoridade V3 esta ativa");
        Assert.Equal(PositioningV3DiagnosticReplay.RejectedWithAuthority, replay.RejectionReason);
        Assert.Equal(0, replay.AuthorityLeaseCount);
    }

    // ---------------------------------------------------------------- 3
    [Fact]
    public void DiagnosticReplayCannotAcquireAuthoritativeMovementLease()
    {
        var guard = new OpeningRouteCanaryGuard(mode: CanaryTeamMode.CtSingle, navMesh: LoadMirageNav());
        Assert.True(guard.TryStartCanaryForRound(
            1, 2, "diag", "CT", "Anchor", HalterSpot, "A",
            StartX, StartY, StartZ, TargetX, TargetY, TargetZ, 100,
            isOpeningPhase: true, isBombPlanted: false, hasC4: false,
            isNeuralRedirect: true, diagnosticReplay: true));
        Assert.Null(guard.LeaseManager.GetActiveLeaseForSlot(2));
        Assert.False(guard.LeaseManager.IsSlotLeasedByCanary(2, 1));
    }

    // ---------------------------------------------------------------- 4
    [Fact]
    public void DiagnosticReplayCannotCountAsGrant()
    {
        var replay = new PositioningV3DiagnosticReplay();
        var session = MakeSession();
        FeedFullPassTicks(replay, session);
        replay.RecordTerminal(session, "COMPLETED", 1, 400);

        Assert.Equal(0, replay.CommittedGrantCount);
        Assert.Equal(0, replay.HandoffCount);
        Assert.All(replay.Results, r =>
        {
            Assert.Equal(0, r.CommittedGrantCount);
            Assert.Equal(0, r.AuthorityLeaseCount);
            Assert.Equal(0, r.NeuralMovementLeaseCount);
        });
    }

    // ---------------------------------------------------------------- 5
    [Fact]
    public void DiagnosticReplayCannotCountAsCanary()
    {
        var guard = new OpeningRouteCanaryGuard(mode: CanaryTeamMode.CtSingle, navMesh: LoadMirageNav());
        Assert.True(guard.TryStartCanaryForRound(
            1, 2, "diag", "CT", "Anchor", HalterSpot, "A",
            StartX, StartY, StartZ, TargetX, TargetY, TargetZ, 100,
            isOpeningPhase: true, isBombPlanted: false, hasC4: false,
            isNeuralRedirect: true, diagnosticReplay: true));
        Assert.Empty(guard.Records);

        var replay = new PositioningV3DiagnosticReplay();
        Assert.Equal(0, replay.CanaryCount);
    }

    // ---------------------------------------------------------------- 6
    [Fact]
    public void DiagnosticReplayIsMutuallyExclusiveWithAuthority()
    {
        var replay = new PositioningV3DiagnosticReplay();
        Assert.False(replay.TryLoadFromEnvironment(authorityEnabled: true));
        Assert.False(replay.Enabled);
        Assert.Equal(PositioningV3DiagnosticReplay.RejectedWithAuthority, replay.RejectionReason);

        var replay2 = new PositioningV3DiagnosticReplay();
        Assert.False(replay2.TryLoadFromEnvironment(authorityEnabled: false));
        Assert.False(replay2.Enabled);
    }

    // ---------------------------------------------------------------- 7
    [Fact]
    public void DiagnosticReplayAffectsOnlyConfiguredSlot()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(EnabledConfig(slot: 2));

        Assert.True(replay.ShouldStart(1, 2));
        Assert.False(replay.ShouldStart(1, 1));
        Assert.False(replay.ShouldStart(1, 3));
        Assert.False(replay.ShouldStart(1, 8));
    }

    // ---------------------------------------------------------------- 8
    [Fact]
    public void DiagnosticReplayAffectsOnlyConfiguredRounds()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(EnabledConfig(slot: 2, rounds: 1, firstRound: 5));

        Assert.False(replay.ShouldStart(4, 2));
        Assert.True(replay.ShouldStart(5, 2));
        Assert.False(replay.ShouldStart(6, 2));

        var session = MakeSession(roundId: 5);
        FeedFullPassTicks(replay, session, roundId: 5L);
        Assert.False(replay.ShouldStart(5, 2), "um replay por round");
    }

    // ---------------------------------------------------------------- 9
    [Fact]
    public void DiagnosticReplayAutoStops()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(EnabledConfig(slot: 2, rounds: 1));
        Assert.True(replay.ShouldStart(1, 2));

        var session = MakeSession();
        FeedFullPassTicks(replay, session);
        replay.RecordTerminal(session, "COMPLETED", 1, 400);
        replay.MarkAutoStopped();

        Assert.True(replay.AutoStopped);
        Assert.False(replay.ShouldStart(2, 2), "apos o numero configurado de rounds o replay se encerra");
    }

    // ---------------------------------------------------------------- 10
    [Fact]
    public void CandidateRouteAvoidsBlockedEdge1787To1786()
    {
        Assert.Contains((1787, 1786), PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        Assert.Contains((1786, 1787), PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);

        var nav = LoadMirageNav();
        Assert.NotNull(nav);
        var (connected, _, areas) = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            nav!, 2232, 1053,
            PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas,
            PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);

        Assert.True(connected, "o caminho corrigido deve ser conexo");
        Assert.NotEmpty(areas);
        for (int i = 0; i + 1 < areas.Length; i++)
        {
            Assert.False(areas[i] == 1787 && areas[i + 1] == 1786, "o caminho corrigido nao pode usar 1787->1786");
            Assert.False(areas[i] == 1786 && areas[i + 1] == 1787, "o caminho corrigido nao pode usar 1786->1787");
        }
    }

    // ---------------------------------------------------------------- 11
    [Fact]
    public void CandidateRouteAvoidsNoEnterArea1787()
    {
        Assert.Contains(1787, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas);

        var nav = LoadMirageNav();
        Assert.NotNull(nav);
        var (connected, _, areas) = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            nav!, 2232, 1053,
            PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas,
            PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);

        Assert.True(connected);
        Assert.DoesNotContain(1787, areas);
    }

    // ---------------------------------------------------------------- 12
    [Fact]
    public void DiagnosticReplayRequiresFullDwell()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(EnabledConfig());
        var session = MakeSession();
        FeedFullPassTicks(replay, session);

        session.ExecutorState = CanaryExecutorState.DestinationReached;
        session.PhysicalToleranceReached = true;
        session.FinalWaypointReached = true;
        session.LastPhysicalDistanceToDestination = 90.0;
        session.LastSpeedAtTarget = 40f;
        session.DwellCompleted = false;
        session.DwellDurationSeconds = 1.2;

        replay.RecordTerminal(session, "COMPLETED", 1, 400);

        var assessment = replay.AssessGates();
        Assert.False(assessment.AllGatesPassed);
        Assert.False(assessment.Gates["dwell_completed_2_5s"]);
        Assert.Equal(PositioningV3DiagnosticReplay.VerdictDwellFailed, assessment.Verdict);
    }

    // ---------------------------------------------------------------- 13
    [Fact]
    public void DiagnosticReplayDestinationReachedIsReported()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(EnabledConfig());
        var session = MakeSession();
        FeedFullPassTicks(replay, session);

        session.ExecutorState = CanaryExecutorState.DestinationReached;
        session.FinalWaypointReached = true;
        session.PhysicalToleranceReached = true;
        session.DestinationEventObserved = true;
        session.LastPhysicalDistanceToDestination = 88.5;
        session.LastSpeedAtTarget = 55f;
        session.DwellCompleted = true;
        session.DwellDurationSeconds = 2.6;
        session.WaypointIndex = session.Route.OrderedWaypoints.Count;

        replay.RecordTerminal(session, "COMPLETED", 1, 400);

        var assessment = replay.AssessGates();
        var only = Assert.Single(assessment.Sessions);
        Assert.True(only.DestinationReachedEmitted);
        Assert.True(assessment.AllGatesPassed, $"gates falhos: {string.Join(",", assessment.FailedGates)}");
        Assert.Equal(PositioningV3DiagnosticReplay.VerdictApproved, assessment.Verdict);
        Assert.False(assessment.Gates["blocked_edge_1787_1786_unused"] == false);
        Assert.False(assessment.Gates["no_enter_area_1787_unused"] == false);
    }

    // ---------------------------------------------------------------- 14
    [Fact]
    public void Short3CannotStartWithoutReplayPass()
    {
        Assert.False(DiagnosticStageGate.CanStartShort3(null));
        Assert.False(DiagnosticStageGate.CanStartShort3(string.Empty));
        Assert.False(DiagnosticStageGate.CanStartShort3(PositioningV3DiagnosticReplay.VerdictIncomplete));
        Assert.False(DiagnosticStageGate.CanStartShort3(PositioningV3DiagnosticReplay.VerdictDwellFailed));
        Assert.False(DiagnosticStageGate.CanStartShort3(PositioningV3DiagnosticReplay.VerdictExecutorLimitation));
        Assert.False(DiagnosticStageGate.CanStartShort3(PositioningV3DiagnosticReplay.VerdictDidNotBypassBlockedEdge));
        Assert.True(DiagnosticStageGate.CanStartShort3(PositioningV3DiagnosticReplay.VerdictApproved));
        Assert.Equal(DiagnosticStageGate.Short3BlockedReplayNotApproved,
            DiagnosticStageGate.EvaluateShort3(PositioningV3DiagnosticReplay.VerdictIncomplete));
    }

    // ---------------------------------------------------------------- 15
    [Fact]
    public void Canary10CannotStartWithoutShort3Pass()
    {
        Assert.False(DiagnosticStageGate.CanStartCanary10(false));
        Assert.True(DiagnosticStageGate.CanStartCanary10(true));
        Assert.Equal(DiagnosticStageGate.Canary10BlockedShort3NotApproved,
            DiagnosticStageGate.EvaluateCanary10(false));
    }
}
