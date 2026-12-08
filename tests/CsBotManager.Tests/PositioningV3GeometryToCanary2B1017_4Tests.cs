using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Marco 2B.10.17.4 — causa-raiz geometrica, certificacao por segmento, recovery node util e
/// rota candidata. Testes deterministicos, sem CS2 e sem PositioningAuthorityLease.
/// </summary>
public sealed class PositioningV3GeometryToCanary2B1017_4Tests
{
    // Posicoes canonicas do raw REAL de ct_single_local_recovery_v1.
    private const float EntryX = -2327.9f, EntryY = -325.6f, EntryZ = -167.9f;   // ct_b_site_entry
    private const float TargetX = -1393.0f, TargetY = 248.6f, TargetZ = -168.0f; // b_short_pillar_bomb_control
    private const string Spot = "b_short_pillar_bomb_control";

    // Posicao congelada do jam (3/3 sessoes) dentro da area 1787.
    private const float JamX = -2046.2f, JamY = -48.1f, JamZ = -165.97f;

    private static NavMeshGraph Nav => NavMeshGraph.Default;

    private static RouteWaypoint Wp(string name, float x, float y, float z) => new() { Name = name, X = x, Y = y, Z = z };

    // ---------------------------------------------------------------------
    // Areas / bolsao sem saida
    // ---------------------------------------------------------------------

    [Fact]
    public void DeadEndAreaIsPreRegisteredAs1787()
    {
        Assert.Contains(1787, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas);
    }

    [Fact]
    public void SpuriousAdjacency1787_1786IsPreRegistered()
    {
        Assert.Contains((1787, 1786), PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        Assert.Contains((1786, 1787), PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
    }

    [Fact]
    public void JamPositionProjectsToDeadEndArea1787()
    {
        var p = Nav.ProjectPoint(JamX, JamY, JamZ, 120f);
        Assert.True(p.AreaId > 0, "posicao do jam deve projetar em area valida");
        Assert.Equal(1787, p.AreaId);
    }

    [Fact]
    public void Portal1787To1786IsWideEnoughToFoolStaticCertification()
    {
        // Prova de que a checagem estatica de largura NAO detecta a obstrucao:
        // o portal e largo (169.5u) e a altura e compativel, mas a locomocao falha 3/3.
        double width = Nav.GetPortalWidth(1787, 1786);
        Assert.True(width > PositioningV3SegmentCertifier.MinPortalWidthUnits,
            $"portal fisicamente obstruido nao pode reprovar por largura (width={width})");
    }

    [Fact]
    public void StaticCertificationAloneWouldCertifyTheBlockedFinalSegment()
    {
        var segment = PositioningV3SegmentCertifier.CertifySegment(
            0, "ct_b_site_entry", new[] { EntryX, EntryY, EntryZ },
            Spot, new[] { TargetX, TargetY, TargetZ },
            Nav, null, isFinalSegment: true, locomotionMode: "SITE_ENTRY");

        // O segmento historico certifica (conexo, portais largos, alturas validas) e mesmo assim
        // nao e executavel. Este e o falso positivo estrutural que o marco documenta.
        Assert.True(segment.Certified, segment.FailureReason);
    }

    // ---------------------------------------------------------------------
    // Rota candidata
    // ---------------------------------------------------------------------

    private static CandidateFinalSegmentBuild BuildCandidate()
    {
        var build = PositioningV3CandidateRouteCatalog.BuildCorrectedFinalSegment(
            Spot, EntryX, EntryY, EntryZ, TargetX, TargetY, TargetZ, Nav, null);
        Assert.True(build.Built, build.Reason);
        return build;
    }

    [Fact]
    public void CandidateRouteIsBuilt()
    {
        var build = BuildCandidate();
        Assert.True(build.Waypoints.Count >= 2);
        Assert.True(build.Certified, string.Join(",", build.SegmentCertification.Where(s => !s.Certified).Select(s => s.FailureReason)));
    }

    [Fact]
    public void CandidateRouteNeverEntersDeadEndArea()
    {
        var build = BuildCandidate();
        Assert.DoesNotContain(1787, build.Waypoints.Select(w => w.NavMeshArea));
    }

    [Fact]
    public void CandidateRouteNodesHaveNonZeroNavArea()
    {
        var build = BuildCandidate();
        Assert.All(build.Waypoints, w => Assert.True(w.NavMeshArea > 0, $"{w.Name} sem NavMeshArea"));
    }

    [Fact]
    public void CandidateRouteMatchesEmpiricallyPassableCorridor()
    {
        // Corredor REAL percorrido por 7 sessoes (via 2172/2013/1868/.../1053).
        var build = BuildCandidate();
        Assert.InRange(build.NavPathLength, 1900.0, 2150.0);
    }

    [Fact]
    public void CandidateRouteDetourStaysUnderPolicyLimit()
    {
        var build = BuildCandidate();
        Assert.True(build.PathToDirectRatio <= 3.0, $"ratio={build.PathToDirectRatio}");
        // direct ~ 1050u -> rota 2024u => 1.93 (corredor alternativo obrigatorio)
        Assert.True(build.NavPathLength / Math.Max(1.0, build.DirectDistance) < 3.0);
    }

    [Fact]
    public void CandidateRouteSegmentsStayUnderExecutorUnit()
    {
        var build = BuildCandidate();
        var pts = build.Waypoints.ToList();
        for (int i = 1; i < pts.Count; i++)
        {
            double d = Math.Sqrt(
                Math.Pow(pts[i].X - pts[i - 1].X, 2) +
                Math.Pow(pts[i].Y - pts[i - 1].Y, 2) +
                Math.Pow(pts[i].Z - pts[i - 1].Z, 2));
            Assert.True(d <= 265.0, $"segmento {i} = {d:F1}u excede unidade do executor");
        }
    }

    [Fact]
    public void CandidateRouteDoesNotOverwriteHistoricalRoute()
    {
        var original = new List<RouteWaypoint>
        {
            Wp("ct_b_site_entry", EntryX, EntryY, EntryZ),
            Wp(Spot, TargetX, TargetY, TargetZ),
        };
        var snapshot = original.Select(w => (w.Name, w.X, w.Y, w.Z)).ToList();

        var suggestion = new OpeningRouteSuggestion
        {
            RouteId = Spot,
            OrderedWaypoints = new List<RouteWaypoint>(original),
        };
        bool applied = PositioningV3CandidateRouteCatalog.TryApplyCorrectedFinalSegment(suggestion, Nav);

        Assert.True(applied);
        Assert.Equal(snapshot[0], (original[0].Name, original[0].X, original[0].Y, original[0].Z));
        Assert.True(suggestion.OrderedWaypoints.Count > 2);
        Assert.Equal(Spot, suggestion.OrderedWaypoints[^1].Name);
        Assert.Equal(TargetX, suggestion.OrderedWaypoints[^1].X);
    }

    [Fact]
    public void CandidateRouteKeepsTransitionChainAligned()
    {
        var suggestion = new OpeningRouteSuggestion
        {
            RouteId = Spot,
            OrderedWaypoints = new List<RouteWaypoint>
            {
                Wp("ct_b_site_entry", EntryX, EntryY, EntryZ),
                Wp(Spot, TargetX, TargetY, TargetZ),
            },
            TransitionWaypoints = new List<RouteTransitionWaypoint>
            {
                new() { Name = "ct_b_site_entry", X = EntryX, Y = EntryY, Z = EntryZ, NavMeshArea = Nav.ProjectPoint(EntryX, EntryY, EntryZ, 120f).AreaId },
                new() { Name = Spot, X = TargetX, Y = TargetY, Z = TargetZ, NavMeshArea = Nav.ProjectPoint(TargetX, TargetY, TargetZ, 120f).AreaId },
            },
        };

        Assert.True(PositioningV3CandidateRouteCatalog.TryApplyCorrectedFinalSegment(suggestion, Nav));
        Assert.Equal(suggestion.OrderedWaypoints.Count, suggestion.TransitionWaypoints.Count);
        for (int i = 0; i < suggestion.OrderedWaypoints.Count; i++)
        {
            Assert.Equal(suggestion.OrderedWaypoints[i].Name, suggestion.TransitionWaypoints[i].Name);
        }
    }

    // ---------------------------------------------------------------------
    // Certificacao por segmento (gates negativos)
    // ---------------------------------------------------------------------

    [Fact]
    public void TargetMustProjectToWalkableNavMesh()
    {
        var offMesh = PositioningV3SegmentCertifier.CertifySegment(
            0, "a", new[] { EntryX, EntryY, EntryZ },
            "b", new[] { 99999f, 99999f, 99999f },
            Nav, null, isFinalSegment: true, locomotionMode: "SITE_ENTRY");
        Assert.False(offMesh.Certified);
        Assert.StartsWith("WAYPOINT_NOT_PROJECTABLE", offMesh.FailureReason);
    }

    [Fact]
    public void NanCoordinateFailsCertification()
    {
        var seg = PositioningV3SegmentCertifier.CertifySegment(
            0, "a", new[] { float.NaN, 0f, 0f }, "b", new[] { 1f, 2f, 3f },
            Nav, null, true, "SITE_ENTRY");
        Assert.False(seg.Certified);
        Assert.Equal("NAN_COORDINATE", seg.FailureReason);
    }

    [Fact]
    public void UnsupportedLocomotionModeFailsCertification()
    {
        var seg = PositioningV3SegmentCertifier.CertifySegment(
            0, "a", new[] { EntryX, EntryY, EntryZ }, "b", new[] { TargetX, TargetY, TargetZ },
            Nav, null, true, "TELEPORT");
        Assert.False(seg.Certified);
        Assert.Contains("LOCOMOTION_MODE_UNSUPPORTED", seg.FailureReason);
    }

    [Fact]
    public void RouteWithSingleWaypointIsNotCertifiable()
    {
        var report = PositioningV3SegmentCertifier.CertifyRoute(
            Spot, new List<RouteWaypoint> { Wp(Spot, TargetX, TargetY, TargetZ) }, Nav, null, Spot);
        Assert.False(report.AllCertified);
        Assert.Equal("INSUFFICIENT_WAYPOINTS", report.FirstFailure);
    }

    [Fact]
    public void EveryRouteSegmentHasCertification()
    {
        var build = BuildCandidate();
        var wps = build.Waypoints.Select(w => w.ToRouteWaypoint()).ToList();
        var report = PositioningV3SegmentCertifier.CertifyRoute(Spot, wps, Nav, null, Spot);
        Assert.Equal(wps.Count - 1, report.Segments.Count);
        Assert.True(report.FinalSegmentCertified, report.FirstFailure);
        Assert.True(report.AllCertified, report.FirstFailure);
    }

    [Fact]
    public void SegmentCertificationValidatesIntermediateEdges()
    {
        var report = PositioningV3SegmentCertifier.CertifySegment(
            0, "ct_b_site_entry", new[] { EntryX, EntryY, EntryZ },
            Spot, new[] { TargetX, TargetY, TargetZ }, Nav, null, true, "SITE_ENTRY");
        // O caminho intermediario entre as areas deve ter mais de uma aresta validada.
        Assert.True(report.AreaPathLength > 2, $"areaPath={report.AreaPathLength}");
        Assert.True(report.EdgesValidated > 1);
    }

    // ---------------------------------------------------------------------
    // Recovery node util
    // ---------------------------------------------------------------------

    private static RecoveryNodeSelectionResult SelectAtJam()
    {
        var target = Wp(Spot, TargetX, TargetY, TargetZ);
        return PositioningV3RecoveryNodeSelector.SelectRecoveryNode(
            JamX, JamY, JamZ, target, 1787, 1786, Nav);
    }

    [Fact]
    public void RecoveryNodeCannotCoincideWithCurrentPosition()
    {
        var res = SelectAtJam();
        if (res.Selected == null)
        {
            return; // nenhum no aceito: tambem satisfaz a proibicao
        }
        double d = Math.Sqrt(
            Math.Pow(res.Selected.X - JamX, 2) +
            Math.Pow(res.Selected.Y - JamY, 2) +
            Math.Pow(res.Selected.Z - JamZ, 2));
        Assert.True(d >= PositioningV3RecoveryNodeSelector.MinPhysicalDistanceUnits && d <= PositioningV3RecoveryNodeSelector.MaxPhysicalDistanceUnits);
    }

    [Fact]
    public void RecoveryNodeMustBypassBlockedEdge()
    {
        var res = SelectAtJam();
        Assert.True(res.HasUsefulNode);
        Assert.NotNull(res.Selected);
        Assert.True(res.Selected!.PhysicalDistance >= PositioningV3RecoveryNodeSelector.MinPhysicalDistanceUnits);
        Assert.False(res.Selected.ReusesBlockedSegment);

        // O caminho efetivo do no escolhido ate o waypoint principal nao pode conter 1787->1786.
        var (ok, _, path) = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            Nav, res.Selected.AreaId, Nav.ProjectPoint(TargetX, TargetY, TargetZ, 120f).AreaId,
            null, PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        Assert.True(ok);
        for (int i = 1; i < path.Length; i++)
        {
            Assert.False(path[i - 1] == 1787 && path[i] == 1786, "recovery nao pode cruzar a aresta espuria");
        }
    }

    [Fact]
    public void DegenerateRecoveryNodeIsRejected()
    {
        var res = SelectAtJam();
        // A area 1786 e o alvo da aresta bloqueada: nao pode ser aceita como no de recovery.
        var degenerate = res.Candidates.FirstOrDefault(c => c.AreaId == 1786);
        if (degenerate != null)
        {
            Assert.False(degenerate.Accepted);
            Assert.Equal("RECOVERY_NODE_REUSES_BLOCKED_SEGMENT", degenerate.RejectionReason);
        }
        Assert.False(res.Selected?.AreaId == 1786);
    }

    [Fact]
    public void RecoveryNodeMustBeAtLeastFortyEightUnitsAway()
    {
        var res = SelectAtJam();
        foreach (var c in res.Candidates)
        {
            if (c.Accepted)
            {
                Assert.True(c.PhysicalDistance >= 48.0, $"{c.AreaId} aceito com {c.PhysicalDistance:F1}u");
            }
            else if (c.PhysicalDistance < 48.0 && !c.Occupied)
            {
                Assert.Contains(c.RejectionReason, new[]
                {
                    "RECOVERY_NODE_TOO_CLOSE",
                    "RECOVERY_NODE_COINCIDENT_WITH_CURRENT_POSITION",
                    "RECOVERY_NODE_REUSES_BLOCKED_SEGMENT",
                });
            }
        }
    }

    [Fact]
    public void CurrentPositionIsNotRecoverySuccess()
    {
        var res = SelectAtJam();
        Assert.NotNull(res.Selected);
        double d = Math.Sqrt(
            Math.Pow(res.Selected!.X - JamX, 2) +
            Math.Pow(res.Selected.Y - JamY, 2) +
            Math.Pow(res.Selected.Z - JamZ, 2));
        Assert.True(d >= PositioningV3RecoveryNodeSelector.MinPhysicalDistanceUnits,
            $"recovery selecionado a {d:F1}u da posicao atual");
    }

    [Fact]
    public void RecoverySelectionReportsBlockedEdge()
    {
        var res = SelectAtJam();
        Assert.Equal(1787, res.BlockedEdgeFromArea);
        Assert.Equal(1786, res.BlockedEdgeToArea);
    }

    // ---------------------------------------------------------------------
    // Invariantes estruturais
    // ---------------------------------------------------------------------

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    [Fact]
    public void FiftyThreeSpotIndicesRemainStable()
    {
        var profilePath = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        Assert.True(File.Exists(profilePath), profilePath);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(profilePath));
        int count = 0;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                count += prop.Value.GetArrayLength();
            }
        }
        Assert.True(count >= 53, $"spots no profile = {count}");
    }

    [Fact]
    public void HistoricalCanaryArtifactsRemainUnchanged()
    {
        string dir = Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_local_recovery_v1");
        Assert.True(Directory.Exists(dir), dir);
        Assert.True(File.Exists(Path.Combine(dir, "deliverable_evidence.json")));
        Assert.True(File.Exists(Path.Combine(dir, "local_recovery_per_grant.json")));
    }

    [Fact]
    public void DumpCandidateRouteProbeForArtifacts()
    {
        string outDir = Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_geometry_to_canary_v1");
        Directory.CreateDirectory(outDir);

        var build = BuildCandidate();
        var seg = PositioningV3SegmentCertifier.CertifySegment(
            0, "ct_b_site_entry", new[] { EntryX, EntryY, EntryZ }, Spot,
            new[] { TargetX, TargetY, TargetZ }, Nav, null, true, "SITE_ENTRY");
        var wps = build.Waypoints.Select(w => w.ToRouteWaypoint()).ToList();
        var report = PositioningV3SegmentCertifier.CertifyRoute(Spot, wps, Nav, null, Spot);
        var rec = SelectAtJam();

        var payload = new
        {
            generated_by = "PositioningV3GeometryToCanary2B1017_4Tests.DumpCandidateRouteProbeForArtifacts",
            nature = "INFERRED",
            entry_area = Nav.ProjectPoint(EntryX, EntryY, EntryZ, 120f).AreaId,
            target_area = Nav.ProjectPoint(TargetX, TargetY, TargetZ, 120f).AreaId,
            entry_projection_delta = Nav.ProjectPoint(EntryX, EntryY, EntryZ, 120f).DeltaUnits,
            target_projection_delta = Nav.ProjectPoint(TargetX, TargetY, TargetZ, 120f).DeltaUnits,
            direct_distance_units = Math.Round(build.DirectDistance, 2),
            historical_final_segment = new
            {
                certified = seg.Certified,
                failure = seg.FailureReason,
                area_path_length = seg.AreaPathLength,
                edges_validated = seg.EdgesValidated,
                min_portal_width = seg.MinPortalWidth,
                max_height_delta = seg.MaxHeightDelta,
                nav_path_length = seg.NavPathLength,
                physical_distance = seg.PhysicalDistance,
            },
            candidate = new
            {
                waypoint_count = build.Waypoints.Count,
                certified = build.Certified,
                nav_path_length = Math.Round(build.NavPathLength, 2),
                physical_length = Math.Round(build.PhysicalLength, 2),
                path_to_direct_ratio = Math.Round(build.PathToDirectRatio, 4),
                max_segment_length = Math.Round(build.MaxSegmentLength, 2),
                inserted_waypoints = build.InsertedWaypoints,
                decisions = build.Decisions,
                waypoints = build.Waypoints.Select(w => new { w.Name, w.X, w.Y, w.Z, w.NavMeshArea, type = w.TransitionType.ToString() }),
                segment_failures = report.Segments.Where(s => !s.Certified).Select(s => s.FailureReason),
                all_certified = report.AllCertified,
                final_segment_certified = report.FinalSegmentCertified,
            },
            recovery = new
            {
                decision = rec.DecisionCode,
                has_useful_node = rec.HasUsefulNode,
                selected_area = rec.Selected?.AreaId,
                selected_physical = rec.Selected?.PhysicalDistance,
                selected_ratio = rec.Selected?.DetourRatio,
                accepted = rec.Candidates.Where(c => c.Accepted).Select(c => new { c.AreaId, c.PhysicalDistance, c.DetourRatio }),
                rejected = rec.Candidates.Where(c => !c.Accepted).Select(c => new { c.AreaId, c.RejectionReason }),
            },
        };
        File.WriteAllText(Path.Combine(outDir, "route_probe_csharp.json"),
            System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
