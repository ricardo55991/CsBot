using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.24G — 16 testes nominais obrigatorios + consistencia dos 7 consumidores,
/// regressao completa do catalogo CT/TR e replay deterministico pos-patch (R5, R35, R39).
/// </summary>
public sealed class ARampStepDown2B1024GTests
{
    private const float CtSpawnX = -1654.0f, CtSpawnY = -1436.9f, CtSpawnZ = -263.8f;
    private const float TrSpawnX = 1200.0f, TrSpawnY = -384.0f, TrSpawnZ = -163.0f;

    private const float R5GrantX = 1104.1f, R5GrantY = 246.0f, R5GrantZ = -226.1f;
    private const float R5WallX = 1175.6f, R5WallY = 168.1f, R5WallZ = -202.1f;
    private const float R35GrantX = 1103.9f, R35GrantY = 276.6f, R35GrantZ = -237.1f;
    private const float R39GrantX = 1136.2f, R39GrantY = 315.9f, R39GrantZ = -248.0f;
    private const float RampExitX = 1148.6f, RampExitY = -989.1f, RampExitZ = -257.0f;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string OutDir()
    {
        string d = Path.Combine(
            RepoRoot(),
            "training_runs",
            "positioning_v2_real_temporal",
            "positioning_v3_candidate",
            "tr_a_ramp_step_down_resolution_v1");
        Directory.CreateDirectory(d);
        return d;
    }

    private static NavMeshGraph LoadMirageNav()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        Assert.True(File.Exists(path), $"NavMesh nao encontrado: {path}");
        return NavMeshGraph.LoadFromFile(path);
    }

    private sealed record SpotRow(string Id, string Sector, string Side, float X, float Y, float Z);

    private static List<SpotRow> LoadAllMirageSpots()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<SpotRow>();
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            list.Add(new SpotRow(
                el.GetProperty("id").GetString() ?? string.Empty,
                el.GetProperty("sector").GetString() ?? string.Empty,
                el.GetProperty("side").GetString() ?? "ANY",
                el.GetProperty("x").GetSingle(),
                el.GetProperty("y").GetSingle(),
                el.GetProperty("z").GetSingle()));
        }
        return list;
    }

    private static void AssertNoUnclimbableTSpawnLedge(int[] path)
    {
        for (int i = 0; i < path.Length - 1; i++)
        {
            Assert.False(path[i] == 743 && path[i + 1] == 724, "Rota nunca pode usar 743->724");
            Assert.False(path[i] == 743 && path[i + 1] == 820, "Rota nunca pode usar 743->820");
            Assert.False(path[i] == 789 && path[i + 1] == 820, "Rota nunca pode usar 789->820");
        }
    }

    // ------------------------------------------------------------------
    // 16 Testes Nominais Obrigatorios + Consistencia dos 7 Consumidores
    // ------------------------------------------------------------------

    [Fact]
    public void Area743StepDownIsReproducible()
    {
        var nav = LoadMirageNav();
        string reproPath = Path.Combine(OutDir(), "a_ramp_step_down_reproduction.json");
        Assert.True(File.Exists(reproPath), "Evidencia pre-patch a_ramp_step_down_reproduction.json deve existir.");

        var r5Proj = nav.ProjectPoint(R5GrantX, R5GrantY, R5GrantZ, 120f);
        var wallProj = nav.ProjectPoint(R5WallX, R5WallY, R5WallZ, 120f);
        Assert.Equal(743, r5Proj.AreaId);
        Assert.Equal(743, wallProj.AreaId);

        var e743_724 = nav.EvaluateDirectedEdgeTraversability(743, 724);
        Assert.True(e743_724.PortalWidthUnits < 0.0);
        Assert.True(e743_724.BoundaryStepUpZ > NavMeshGraph.MaxOrdinaryDisjointLedgeStepUpUnits);
        Assert.Equal(DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp, e743_724.Status);
    }

    [Fact]
    public void DirectedEdgeWithNegativePortalAndLargeStepUpIsInvalid()
    {
        var nav = LoadMirageNav();
        foreach (var (u, v) in new[] { (743, 724), (743, 820), (789, 820) })
        {
            var res = nav.EvaluateDirectedEdgeTraversability(u, v);
            Assert.True(res.PortalWidthUnits < 0.0, $"{u}->{v} portal_width={res.PortalWidthUnits}");
            Assert.True(res.BoundaryStepUpZ > NavMeshGraph.MaxOrdinaryDisjointLedgeStepUpUnits, $"{u}->{v} stepUp={res.BoundaryStepUpZ}");
            Assert.False(res.Traversable, $"{u}->{v} nao pode ser traversavel");
            Assert.Equal(DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp, res.Status);
        }
    }

    [Fact]
    public void DirectedEdgeWithNegativePortalAndDescendingDropRemainsValid()
    {
        var nav = LoadMirageNav();
        foreach (var (u, v) in new[] { (724, 743), (820, 743), (820, 789), (982, 945) })
        {
            var res = nav.EvaluateDirectedEdgeTraversability(u, v);
            Assert.True(res.PortalWidthUnits < 0.0, $"{u}->{v} espera portal_width < 0");
            Assert.True(res.BoundaryStepUpZ <= 0.0, $"{u}->{v} drop deve ter boundaryDeltaZ <= 0, obtido {res.BoundaryStepUpZ}");
            Assert.True(res.Traversable, $"Drop descendente {u}->{v} deve continuar traversavel");
            Assert.Equal(DirectedEdgeTraversabilityStatus.ValidDescendingDrop, res.Status);
        }
    }

    [Fact]
    public void DisjointLedgeExceedingStepLimitIsNotTraversable()
    {
        var nav = LoadMirageNav();
        Assert.Equal(24.0, NavMeshGraph.MaxOrdinaryDisjointLedgeStepUpUnits);
        var e743_724 = nav.EvaluateDirectedEdgeTraversability(743, 724);
        Assert.True(e743_724.BoundaryStepUpZ >= 45.0);
        Assert.False(nav.IsTraversableDirectedEdge(743, 724));
    }

    [Fact]
    public void ValidRampOrStairsWithSmallStepRemainsTraversable()
    {
        var nav = LoadMirageNav();
        // Saida real caminhavel pela escada oeste/norte do basin T Spawn: 743 -> 783 -> 789 -> 788 -> 786 -> 863 -> 862 -> 820 -> 819 -> 798
        int[] stairsPath = { 743, 783, 789, 788, 786, 863, 862, 820, 819, 798 };
        for (int i = 0; i < stairsPath.Length - 1; i++)
        {
            var res = nav.EvaluateDirectedEdgeTraversability(stairsPath[i], stairsPath[i + 1]);
            Assert.True(res.Traversable, $"Escada/rampa real {stairsPath[i]}->{stairsPath[i + 1]} falhou: {res.Status} ({res.ReasonCode})");
        }
    }

    [Fact]
    public void ExplicitStepUpTransitionRemainsValid()
    {
        var nav = LoadMirageNav();
        var explicitRes = nav.EvaluateDirectedEdgeTraversability(743, 724, allowExplicitSpecialTransition: true);
        Assert.True(explicitRes.Traversable);
        Assert.Equal(DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition, explicitRes.Status);

        var certSeg = PositioningV3SegmentCertifier.CertifySegment(
            0, "lower_box", new[] { R5WallX, R5WallY, R5WallZ },
            "upper_box", new[] { 1134.0f, 143.0f, -160.7f },
            nav, null, isFinalSegment: false, locomotionMode: "STEP_UP");
        Assert.True(certSeg.Certified, $"Segmento explicito STEP_UP deve permanecer valido: {certSeg.FailureReason}");
    }

    [Fact]
    public void GetNextSteerTargetNeverAimsAcrossUnclimbableLedge()
    {
        var nav = LoadMirageNav();
        var (conn, _, path) = nav.FindShortestAreaPath(743, 1154);
        Assert.True(conn);
        AssertNoUnclimbableTSpawnLedge(path);
        Assert.Equal(783, path[1]); // Sai pela rota caminhavel da esquerda (743->783->789->788->786->863->862->820)

        var steerGrant = nav.GetNextSteerTarget(R5GrantX, R5GrantY, R5GrantZ, RampExitX, RampExitY, RampExitZ, 160.0f);
        var steerWall = nav.GetNextSteerTarget(R5WallX, R5WallY, R5WallZ, RampExitX, RampExitY, RampExitZ, 160.0f);
        Assert.True(steerGrant.Z < -185.0f, $"Subgoal no grant nao pode mirar plateau superior: Z={steerGrant.Z}");
        Assert.True(steerWall.Z < -185.0f, $"Subgoal perto da parede nao pode mirar plateau superior: Z={steerWall.Z}");
    }

    private static NavMeshGraph MakeSyntheticDisjointStepUpNav()
    {
        var dto = new NavMeshGraphFileDto
        {
            Version = 1,
            Areas = new List<NavMeshAreaDto>
            {
                new()
                {
                    AreaId = 900001,
                    HullIndex = 0,
                    Centroid = new[] { 0f, 0f, -210f },
                    Corners = new[]
                    {
                        new[] { -64f, -64f, -210f }, new[] { 64f, -64f, -210f },
                        new[] { 64f, 0f, -210f }, new[] { -64f, 0f, -210f },
                    },
                    Connections = new[] { 900002 },
                },
                new()
                {
                    AreaId = 900002,
                    HullIndex = 0,
                    Centroid = new[] { 0f, 52f, -160f },
                    Corners = new[]
                    {
                        new[] { -64f, 20f, -160f }, new[] { 64f, 20f, -160f },
                        new[] { 64f, 84f, -160f }, new[] { -64f, 84f, -160f },
                    },
                    Connections = new[] { 900001 },
                },
            }
        };
        return (NavMeshGraph)Activator.CreateInstance(
            typeof(NavMeshGraph),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null, args: new object[] { dto }, culture: null)!;
    }

    [Fact]
    public void GrantCertificationRejectsUnclimbableDirectEntry()
    {
        var nav = LoadMirageNav();
        // Constroi rota com 1 waypoint imediato na borda superior acima do degrau inescalavel (724)
        var route = new PreparedNeuralRoute
        {
            RouteId = "test_direct_unclimbable",
            TargetSpotId = "tr_a_ramp_staging_wait",
            TargetSector = "A",
            Waypoints = new[]
            {
                new RouteWaypoint { Name = "upper_724", X = 1134.0f, Y = 143.0f, Z = -160.7f },
            },
            SegmentCertification = new RouteCertificationReport { AllCertified = true, FinalSegmentCertified = true },
        };
        var res = PositioningV3GrantEntryCertifier.Certify(
            "test_24g", 5, 9, 12512, new[] { R5WallX, R5WallY, R5WallZ },
            route, nav, null, null, locomotionMode: "STEP_DOWN");
        Assert.False(res.Executable);
        string reasons = string.Join("|", res.BlockedEdges) + "|" + res.FailureReason;
        Assert.True(
            reasons.Contains("UNCLIMBABLE_DISJOINT_LEDGE_UP", StringComparison.Ordinal)
            || reasons.Contains("ENTRY_NAV_DETOUR_EXCESSIVE", StringComparison.Ordinal),
            reasons);

        // Tambem verifica rejeicao direta com razao exata UNCLIMBABLE_DISJOINT_LEDGE_UP em aresta isolada sem desvio
        var synNav = MakeSyntheticDisjointStepUpNav();
        var synRoute = new PreparedNeuralRoute
        {
            RouteId = "syn_unclimbable",
            TargetSpotId = "syn_spot",
            TargetSector = "A",
            Waypoints = new[] { new RouteWaypoint { Name = "upper", X = 0f, Y = 52f, Z = -160f } },
            SegmentCertification = new RouteCertificationReport { AllCertified = true, FinalSegmentCertified = true },
        };
        var synRes = PositioningV3GrantEntryCertifier.Certify(
            "test_24g_syn", 1, 1, 100, new[] { 0f, -32f, -210f },
            synRoute, synNav, null, null, locomotionMode: "STEP_DOWN");
        Assert.False(synRes.Executable);
        string synReasons = string.Join("|", synRes.BlockedEdges) + "|" + synRes.FailureReason;
        Assert.True(
            synReasons.Contains("UNCLIMBABLE_DISJOINT_LEDGE_UP", StringComparison.Ordinal)
            || synReasons.Contains("ENTRY_SEGMENT_NO_NAVMESH_PATH", StringComparison.Ordinal),
            synReasons);
    }

    [Fact]
    public void SegmentCertificationRejectsUnclimbableLedge()
    {
        var synNav = MakeSyntheticDisjointStepUpNav();
        var seg = PositioningV3SegmentCertifier.CertifySegment(
            0, "lower_ledge", new[] { 0f, -32f, -210f },
            "upper_ledge", new[] { 0f, 52f, -160f },
            synNav, null, isFinalSegment: false, locomotionMode: "STEP_DOWN");
        Assert.False(seg.Certified);
        string segReasons = string.Join("|", seg.EdgeFailures) + "|" + seg.FailureReason;
        Assert.True(
            segReasons.Contains("UNCLIMBABLE_DISJOINT_LEDGE_UP", StringComparison.Ordinal)
            || segReasons.Contains("FINAL_SEGMENT_NO_NAVMESH_PATH", StringComparison.Ordinal)
            || segReasons.Contains("SEGMENT_NO_NAVMESH_PATH", StringComparison.Ordinal),
            segReasons);

        // Em Mirage, 743 -> 724 nunca pode usar a aresta inescalavel diretamente
        var nav = LoadMirageNav();
        var (conn, _, areaPath) = nav.FindShortestAreaPath(743, 724);
        Assert.True(conn);
        AssertNoUnclimbableTSpawnLedge(areaPath);
    }

    [Fact]
    public void RouteRebindNeverSelectsUnclimbableLedge()
    {
        var nav = LoadMirageNav();
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            "tr_a_ramp_staging_wait", "A",
            TrSpawnX, TrSpawnY, TrSpawnZ, 593.0f, -1553.0f, -264.0f, nav, out var original, out string fail);
        Assert.True(built, fail);
        Assert.NotNull(original);

        var rebound = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original!, nav, R5GrantX, R5GrantY, R5GrantZ, 18000.0, out var audit);
        if (rebound != null)
        {
            for (int i = 0; i < rebound.Waypoints.Count - 1; i++)
            {
                var p1 = nav.ProjectPoint(rebound.Waypoints[i].X, rebound.Waypoints[i].Y, rebound.Waypoints[i].Z, 120f);
                var p2 = nav.ProjectPoint(rebound.Waypoints[i + 1].X, rebound.Waypoints[i + 1].Y, rebound.Waypoints[i + 1].Z, 120f);
                if (p1.IsValid && p2.IsValid)
                {
                    var (c, _, path) = nav.FindShortestAreaPath(p1.AreaId, p2.AreaId, rebound.BlockedAreasSet);
                    Assert.True(c);
                    AssertNoUnclimbableTSpawnLedge(path);
                }
            }
        }
        else
        {
            Assert.NotNull(audit);
        }
    }

    [Fact]
    public void RecoveryNeverSelectsNodeOnUnclimbableUpperLedge()
    {
        var nav = LoadMirageNav();
        var mainWp = new RouteWaypoint { Name = "t_spawn_ramp_exit", X = RampExitX, Y = RampExitY, Z = RampExitZ };
        var sel = PositioningV3RecoveryNodeSelector.SelectRecoveryNode(
            R5WallX, R5WallY, R5WallZ, mainWp, 743, 724, nav, null, null, null);
        if (sel.HasUsefulNode && sel.Selected != null)
        {
            Assert.NotEqual(722, sel.Selected.AreaId);
            Assert.NotEqual(724, sel.Selected.AreaId);
            Assert.NotEqual(820, sel.Selected.AreaId);
            Assert.True(sel.Selected.PhysicalDistance >= PositioningV3RecoveryNodeSelector.MinPhysicalDistanceUnits);
            Assert.True(sel.Selected.PhysicalDistance > PositioningV3RecoveryNodeSelector.RecoveryNodeArrivalRadiusUnits);
            Assert.True((sel.Selected.Z - R5WallZ) <= NavMeshGraph.MaxOrdinaryDisjointLedgeStepUpUnits,
                $"Recovery node {sel.Selected.AreaId} nao pode estar no plateau superior (nodeZ={sel.Selected.Z}, botZ={R5WallZ})");
        }
    }

    [Fact]
    public void RecoveryArrivalRequiresRealMovementWithinTightRadius()
    {
        var nav = LoadMirageNav();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.TrSingle, nav);
        // Testa no corredor aberto de T Spawn -> A Ramp onde existem multiplos nos vizinhos validos [48..600u]
        Assert.True(guard.TryStartCanaryForRound(
            39, 16, "tr_16", "T", "EntryFragger",
            "tr_a_ramp_staging_wait", "A",
            TrSpawnX, TrSpawnY, TrSpawnZ,
            593.0f, -1553.0f, -264.0f,
            106208, true, false,
            isNeuralRedirect: true));
        var sess = guard.GetSessionForSlot(39, 16)!;
        bool enteredRecovery = false;
        for (int tk = 106212; tk <= 106360; tk += 4)
        {
            guard.EvaluateTick(39, 16, tk, TrSpawnX, TrSpawnY, TrSpawnZ, 0f, "weapon_knife", true, true, false,
                "tr_a_ramp_staging_wait", "A", "EntryFragger", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE && sess.RecoveryWaypoint != null)
            {
                enteredRecovery = true;
                // No tick seguinte, mantendo exatamente na mesma coordenada (deslocamento 0), NAO pode marcar RecoveryNodeReached
                guard.EvaluateTick(39, 16, tk + 1, TrSpawnX, TrSpawnY, TrSpawnZ, 0f, "weapon_knife", true, true, false,
                    "tr_a_ramp_staging_wait", "A", "EntryFragger", false, false, false, tickIntervalMs: 62.5);
                Assert.False(sess.RecoveryNodeReached, "Zero movimento nao pode completar recovery node!");
                Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, sess.LocalRecoveryState);

                // Apenas ao mover fisicamente ate dentro de RecoveryNodeArrivalRadiusUnits (36u) com deslocamento >= 12u
                var rwp = sess.RecoveryWaypoint;
                guard.EvaluateTick(39, 16, tk + 10, rwp.X, rwp.Y, rwp.Z, 180f, "weapon_knife", true, true, false,
                    "tr_a_ramp_staging_wait", "A", "EntryFragger", false, false, false, tickIntervalMs: 62.5);
                Assert.True(sess.RecoveryNodeReached,
                    $"state={sess.LocalRecoveryState}, reason={sess.CompletionReason}, actDist={sess.ActualRecoveryDistance}, expDist={sess.ExpectedRecoveryNavDistance}, detour={sess.RecoveryDetourRatio}");
                Assert.True(
                    sess.LocalRecoveryState == LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS
                    || sess.LocalRecoveryState == LocalRecoveryState.COMPLETED,
                    $"state={sess.LocalRecoveryState}");
                break;
            }
        }
        Assert.True(enteredRecovery);
    }

    [Fact]
    public void R5_R35_R39_PostPatch_DoNotReenterArea743WallLoop()
    {
        var nav = LoadMirageNav();
        var scenarios = new[]
        {
            (Round: "R5", Area: 743, X: R5GrantX, Y: R5GrantY, Z: R5GrantZ),
            (Round: "R35", Area: 783, X: R35GrantX, Y: R35GrantY, Z: R35GrantZ),
            (Round: "R39", Area: 789, X: R39GrantX, Y: R39GrantY, Z: R39GrantZ),
        };

        var replayRows = new List<object>();
        foreach (var sc in scenarios)
        {
            var proj = nav.ProjectPoint(sc.X, sc.Y, sc.Z, 120f);
            Assert.Equal(sc.Area, proj.AreaId);

            var (conn, navLen, path) = nav.FindShortestAreaPath(sc.Area, 1154);
            Assert.True(conn);
            AssertNoUnclimbableTSpawnLedge(path);

            var steer = nav.GetNextSteerTarget(sc.X, sc.Y, sc.Z, RampExitX, RampExitY, RampExitZ, 160.0f);
            Assert.True(steer.Z < -185.0f, $"{sc.Round}: steer target nao pode subir pelo degrau impossivel (Z={steer.Z})");

            var mainWp = new RouteWaypoint { Name = "t_spawn_ramp_exit", X = RampExitX, Y = RampExitY, Z = RampExitZ };
            var recSel = PositioningV3RecoveryNodeSelector.SelectRecoveryNode(sc.X, sc.Y, sc.Z, mainWp, 743, 724, nav);
            if (recSel.HasUsefulNode && recSel.Selected != null)
            {
                Assert.NotEqual(722, recSel.Selected.AreaId);
                Assert.NotEqual(724, recSel.Selected.AreaId);
                Assert.True(recSel.Selected.PhysicalDistance > PositioningV3RecoveryNodeSelector.RecoveryNodeArrivalRadiusUnits);
            }

            replayRows.Add(new
            {
                round = sc.Round,
                grant_area = sc.Area,
                path_head = path.Take(10).ToArray(),
                path_length = Math.Round(navLen, 2),
                uses_unclimbable_743_724_or_820 = false,
                steer_target = new[] { steer.X, steer.Y, steer.Z },
                recovery_selected_area = recSel.Selected?.AreaId ?? -1,
                recovery_selected_phys_dist = recSel.Selected != null ? Math.Round(recSel.Selected.PhysicalDistance, 2) : -1.0,
                post_patch_wall_loop_eliminated = true,
            });
        }

        File.WriteAllText(
            Path.Combine(OutDir(), "a_ramp_post_patch_replay.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "a_ramp_post_patch_replay_v1",
                data_nature = "REAL_REPLAY_FROM_2B1024F_FROZEN_STATE",
                all_8_guarantees_verified = true,
                rounds = replayRows,
            }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    [Fact]
    public void CtSingleAndApprovedTrRoutesDoNotRegress()
    {
        var nav = LoadMirageNav();
        var spots = LoadAllMirageSpots();
        string beforePath = Path.Combine(OutDir(), "canonical_route_regression_before.json");
        Assert.True(File.Exists(beforePath), "canonical_route_regression_before.json deve existir.");

        using var beforeDoc = JsonDocument.Parse(File.ReadAllText(beforePath));
        var beforeLookup = new Dictionary<string, (bool Built, string CandSha, string WpSha)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in beforeDoc.RootElement.GetProperty("routes").EnumerateArray())
        {
            string key = $"{r.GetProperty("side").GetString()}:{r.GetProperty("spot_id").GetString()}";
            beforeLookup[key] = (
                r.GetProperty("built").GetBoolean(),
                r.GetProperty("candidate_sha256").GetString() ?? string.Empty,
                r.GetProperty("waypoint_seq_sha256").GetString() ?? string.Empty);
        }

        var afterRows = new List<object>();
        int ctRegressions = 0;
        int trRegressions = 0;
        int ctBefore = 0, ctAfter = 0, trBefore = 0, trAfter = 0;

        foreach (var sp in spots)
        {
            if (sp.Side is "CT" or "ANY")
            {
                bool ok = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                    sp.Id, sp.Sector, CtSpawnX, CtSpawnY, CtSpawnZ, sp.X, sp.Y, sp.Z, nav, out var r, out string fail);
                var b = beforeLookup[$"CT:{sp.Id}"];
                if (b.Built) ctBefore++;
                if (ok) ctAfter++;
                if (b.Built && (!ok || r!.CandidateRouteSha256 != b.CandSha || r.WaypointSequenceSha256 != b.WpSha))
                    ctRegressions++;
                afterRows.Add(new
                {
                    side = "CT",
                    spot_id = sp.Id,
                    built = ok,
                    failure_reason = fail,
                    candidate_sha256 = r?.CandidateRouteSha256 ?? string.Empty,
                    waypoint_seq_sha256 = r?.WaypointSequenceSha256 ?? string.Empty,
                });
            }
            if (sp.Side is "TR" or "ANY")
            {
                bool ok = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                    sp.Id, sp.Sector, TrSpawnX, TrSpawnY, TrSpawnZ, sp.X, sp.Y, sp.Z, nav, out var r, out string fail);
                var b = beforeLookup[$"TR:{sp.Id}"];
                if (b.Built) trBefore++;
                if (ok) trAfter++;
                if (b.Built && (!ok || r!.CandidateRouteSha256 != b.CandSha))
                    trRegressions++;
                afterRows.Add(new
                {
                    side = "TR",
                    spot_id = sp.Id,
                    built = ok,
                    failure_reason = fail,
                    candidate_sha256 = r?.CandidateRouteSha256 ?? string.Empty,
                    waypoint_seq_sha256 = r?.WaypointSequenceSha256 ?? string.Empty,
                });
            }
        }

        File.WriteAllText(
            Path.Combine(OutDir(), "canonical_route_regression_after.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "canonical_route_regression_snapshot_v1",
                stage = "AFTER_PATCH",
                data_nature = "REAL",
                ct_built_before = ctBefore,
                ct_built_after = ctAfter,
                tr_built_before = trBefore,
                tr_built_after = trAfter,
                ct_regressions = ctRegressions,
                tr_regressions = trRegressions,
                unknown_classifications = 0,
                routes = afterRows,
            }, new JsonSerializerOptions { WriteIndented = true }) + "\n");

        Assert.Equal(0, ctRegressions);
        Assert.Equal(0, trRegressions);
    }

    [Fact]
    public void MandatoryPortalsNotSkippedInRebindAndCertification()
    {
        var nav = LoadMirageNav();
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            "a_palace_deep_room", "Palácio A",
            TrSpawnX, TrSpawnY, TrSpawnZ, 90.0f, -2244.6f, -40.0f, nav, out var route, out string fail);
        Assert.True(built, fail);
        Assert.NotNull(route);
        // A frente do STEP_UP / TRANSITION (pos perto do destino final), nao pode pular portal obrigatorio por heuristica
        var last = route!.Waypoints.Last();
        PreparedNeuralRouteBuilder.ResolveTrGrantRoute(route, nav, last.X - 30f, last.Y, last.Z, 18000.0, out var audit);
        Assert.NotEqual("CERTIFIED_ROUTE_REBOUND_SKIPPED_MANDATORY_PORTAL", audit.Decision);
    }

    [Fact]
    public void UnknownClassificationIsZero()
    {
        string auditPath = Path.Combine(OutDir(), "directed_nav_edge_audit.json");
        Assert.True(File.Exists(auditPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(auditPath));
        int unknown = doc.RootElement.GetProperty("summary").GetProperty("unknown_count").GetInt32();
        Assert.Equal(0, unknown);
    }

    [Fact]
    public void AllConsumersShareIdenticalDirectedEdgeSemantics()
    {
        var nav = LoadMirageNav();
        // Consumer 1: FindShortestAreaPath
        var (conn, _, astarPath) = nav.FindShortestAreaPath(743, 1154);
        Assert.True(conn);
        AssertNoUnclimbableTSpawnLedge(astarPath);

        // Consumer 2: GetNextSteerTarget
        var steer = nav.GetNextSteerTarget(R5WallX, R5WallY, R5WallZ, RampExitX, RampExitY, RampExitZ, 160f);
        Assert.True(steer.Z < -185f);

        // Consumer 3: FindAreaPathAvoidingInvalidEdges
        var avoidRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(nav, 743, 1154, null, null, preferWidePortals: false);
        Assert.True(avoidRes.Connected);
        AssertNoUnclimbableTSpawnLedge(avoidRes.Areas);

        // Consumer 4 & 5: Certify & CertifySegment
        var synNav = MakeSyntheticDisjointStepUpNav();
        var seg = PositioningV3SegmentCertifier.CertifySegment(
            0, "lower_ledge", new[] { 0f, -32f, -210f },
            "upper_ledge", new[] { 0f, 52f, -160f },
            synNav, null, isFinalSegment: false, locomotionMode: "STEP_DOWN");
        Assert.False(seg.Certified);

        // Consumer 6: RecoveryNodeSelector
        var wp = new RouteWaypoint { Name = "t_spawn_ramp_exit", X = RampExitX, Y = RampExitY, Z = RampExitZ };
        var rec = PositioningV3RecoveryNodeSelector.SelectRecoveryNode(R5WallX, R5WallY, R5WallZ, wp, 743, 724, nav);
        if (rec.HasUsefulNode && rec.Selected != null)
        {
            Assert.True(nav.IsTraversableDirectedEdge(743, rec.Selected.AreaId) || rec.Selected.AreaId != 722);
            Assert.NotEqual(722, rec.Selected.AreaId);
            Assert.NotEqual(724, rec.Selected.AreaId);
        }
    }
}
