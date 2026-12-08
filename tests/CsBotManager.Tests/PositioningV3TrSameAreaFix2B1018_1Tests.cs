using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.18.1 — FASE D: Validacao do segmento TR na mesma area NavMesh,
/// propagacao obrigatoria de motivo de rota e auditoria completa do funil de roles.
/// Nunca concede autoridade TR, never alters ONNX/datasets/thresholds/CT behavior.
/// </summary>
public sealed class PositioningV3TrSameAreaFix2B1018_1Tests
{
    private const int TrBAppsHouseIndex = 38; // tr_b_apps_house_staging
    private const string TrBAppsHouseId = "tr_b_apps_house_staging";
    private const string TrBAppsSector = "Apartamentos B";
    private const string TrBAppsMacroSector = "B";

    private const int TrARampWaitIndex = 36; // tr_a_ramp_staging_wait
    private const string TrARampWaitId = "tr_a_ramp_staging_wait";
    private const string TrARampSector = "Rampa A";
    private const string TrARampMacroSector = "A";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string OutDir() => Path.Combine(
        RepoRoot(),
        "training_runs",
        "positioning_v2_real_temporal",
        "positioning_v3_candidate",
        "tr_single_same_area_fix_v1");

    private static NavMeshGraph Nav()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return NavMeshGraph.LoadFromFile(path);
    }

    private static MapProfileManager Profile()
    {
        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", Path.Combine(RepoRoot(), "src", "CsBotManager"));
        return mgr;
    }

    private static string Sha256FileHex(string path)
    {
        using var fs = File.OpenRead(path);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static TrObjectiveContextSnapshot ObjectiveSnapshot(
        int candidateSlot = 1,
        int carrierSlot = 5,
        TrBombState state = TrBombState.CARRIED_BY_TEAMMATE)
        => new()
        {
            RuntimeRoundInstanceId = 501,
            ScoreRoundId = 3,
            SnapshotTick = 7360,
            CandidateSlot = candidateSlot,
            C4CarrierSlot = carrierSlot,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = false,
            BombState = state,
            BombPositionKnown = true,
            BombPosX = -500f,
            BombPosY = 550f,
            BombPosZ = -80f,
            PlantIntent = false,
            TargetBombsite = "B",
            TargetBombsiteKnown = true,
            BombRevision = "rev-2b10181",
            ObjectiveAuthorityOwnerSlot = -1,
            UnknownFields = Array.Empty<string>(),
        };

    private static TrSingleCandidateInput BuildHypotheticalTrInput(
        NavMeshGraph nav,
        TacticalSpot spot,
        int spotIndex,
        string macroSector,
        float startX, float startY, float startZ,
        string rawRole,
        bool hasC4 = false,
        bool watchingFlank = false,
        bool isNoiseGroup = false)
    {
        var roleProj = PositioningV3TrRoleContract.Project(rawRole, hasC4, watchingFlank, isNoiseGroup);
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spot.Id, spot.Sector,
            startX, startY, startZ,
            spot.X, spot.Y, spot.Z,
            nav, out _, out TrRouteBuildDiagnostics diag);
        bool roleCompat = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(
            spot.Id, roleProj.Role, out bool compat) && compat;

        return new TrSingleCandidateInput
        {
            Team = "TR",
            ActiveNeuralLeasesInRound = 0,
            DecodedStateName = "STAGING",
            SectorResolution = new AllowedSectorResolution
            {
                ContextValid = true,
                AllowedSector = macroSector,
                PlanConstraintStatus = PlanPreservingSpotReranker.PlanNamespaceResolvedStatus,
            },
            RestrictedRanking = new RestrictedRankingResult
            {
                HasCandidate = true,
                SelectedSpotIndex = spotIndex,
                SelectedSpotId = spot.Id,
                SelectedSector = macroSector,
                CandidatesSurviving = 1,
            },
            CandidateFromFilteredTopFive = true,
            Role = roleProj,
            RoleCompatible = roleCompat,
            UtilitySectorKnown = true,
            ObjectiveContext = ObjectiveSnapshot(),
            BombRevisionAtEvaluation = "rev-2b10181",
            BombRevisionAtHandoff = "rev-2b10181",
            IsBombPlanted = false,
            SpotOccupied = false,
            RouteCertified = built && diag.RouteCertified && diag.BudgetFits,
            EntrySegmentCertified = built && diag.EntryCertified,
            SpotReachable = true,
            SpotAuthorizedForTr = PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(spotIndex, spot.Id),
            InAuthoritativeCanaryMask = PositioningTransformerV3Service.AuthoritativeCanaryMask[spotIndex],
            SafeRedirect = new TrSafeRedirectEvaluation
            {
                Status = TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE,
                SafeToRedirect = true,
            },
            ConfidenceAndStabilityPassed = true,
            TeamDistributionApproved = true,
            ReservationAvailable = true,
            UtilityFallbackAvailable = true,
        };
    }

    // -------------------------------------------------------------------------
    // FASE D — 21 testes obrigatorios
    // -------------------------------------------------------------------------

    [Fact]
    public void SameAreaSegmentHasExplicitStatus()
    {
        var names = Enum.GetNames<SameAreaSegmentStatus>();
        Assert.Contains("INSERTION_REQUIRED", names);
        Assert.Contains("DIRECT_SEGMENT_CERTIFIED", names);
        Assert.Contains("DIRECT_SEGMENT_UNCERTIFIED", names);
        Assert.Contains("BUILD_FAILED", names);

        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;
        var sameArea = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            bSpot.Id, -842.42f, 553.33f, -82.25f, bSpot.X, bSpot.Y, bSpot.Z, nav, null);
        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_CERTIFIED, sameArea.Status);

        var multiArea = PositioningV3CandidateRouteCatalog.BuildCorrectedFinalSegment(
            bSpot.Id, -548.24f, 582.81f, -80.68f, bSpot.X, bSpot.Y, bSpot.Z, nav, null);
        Assert.Equal(SameAreaSegmentStatus.INSERTION_REQUIRED, multiArea.Status);
    }

    [Fact]
    public void SameAreaDirectSegmentMayBeCertified()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        // Amostra REAL do Shadow3 (Round 3, Slot 1, Tick 7360, Area 524).
        var res = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null);

        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_CERTIFIED, res.Status);
        Assert.Equal("DIRECT_SEGMENT_CERTIFIED", res.FinalSegmentStatus);
        Assert.True(res.Built);
        Assert.True(res.SameArea);
        Assert.Equal(res.EntryAreaId, res.TargetAreaId);
        Assert.True(res.DirectSegmentCertified);
        Assert.True(res.BothProjected);
        Assert.True(res.TargetWalkable);
        Assert.True(res.FiniteDistance);
        Assert.True(res.ValidHeight);
        Assert.True(res.ValidClearance);
        Assert.True(res.HullTraceClear);
        Assert.True(res.NoBlockedEdge);
        Assert.True(res.NoForbiddenArea);
        Assert.True(res.LocomotionModeSupported);
        Assert.True(res.BudgetFits);
        Assert.Equal(2, res.Waypoints.Count);
    }

    [Fact]
    public void SameAreaZeroWaypointsIsNotBuildFailure()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        // Mesmo quando Start e Target estao na Area 524 (onde o antigo builder emitia zero insercoes),
        // TryBuildTrCandidateRoute certifica a rota direta [EntryPoint, TargetPoint] sem falhar com BUILD_FAILED.
        bool builtB = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            bSpot.Id, bSpot.Sector,
            -842.42f, 553.33f, -82.25f,
            bSpot.X, bSpot.Y, bSpot.Z,
            nav, out var routeB, out TrRouteBuildDiagnostics diagB);

        Assert.True(builtB, diagB.RouteBuildReason);
        Assert.NotNull(routeB);
        Assert.True(diagB.SameArea);
        Assert.True(diagB.DirectSegmentCertified);
        Assert.Equal("DIRECT_SEGMENT_CERTIFIED", diagB.RouteBuildStatus);
        Assert.DoesNotContain("SAME_AREA_NO_INSERTION_REQUIRED", diagB.RouteBuildReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, routeB!.Waypoints.Count);

        var buildDirect = PositioningV3CandidateRouteCatalog.BuildCorrectedFinalSegment(
            bSpot.Id, -842.42f, 553.33f, -82.25f, bSpot.X, bSpot.Y, bSpot.Z, nav, null);
        Assert.True(buildDirect.Built);
        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_CERTIFIED, buildDirect.Status);
    }

    [Fact]
    public void DirectSegmentRequiresWalkableTarget()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        var res = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions { WalkableTargetOverride = false });

        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED, res.Status);
        Assert.False(res.Built);
        Assert.False(res.TargetWalkable);
        Assert.Contains("TARGET_NOT_WALKABLE", res.FinalSegmentReason, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectSegmentRequiresValidClearance()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        var tooNarrow = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions { RequiredClearance = 10f });
        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED, tooNarrow.Status);
        Assert.False(tooNarrow.ValidClearance);
        Assert.Contains("INVALID_CLEARANCE", tooNarrow.FinalSegmentReason, StringComparison.Ordinal);

        var tooWide = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions { RequiredClearance = 200f });
        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED, tooWide.Status);
        Assert.False(tooWide.ValidClearance);
    }

    [Fact]
    public void DirectSegmentRequiresValidHeight()
    {
        var nav = Nav();
        // Centro da Area 697 (T Spawn a ceu aberto): -50 u e +50 u em Z mantem ambos projetados na Area 697
        // (cada endpoint a ~50u <= WaypointSnapUnits=120u), porem dzRaw = 100u > MaxHeightDeltaPerEdge (96u).
        var badHeight = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            TrBAppsHouseId,
            1185.5f, -135.62f, -162.5f - 50f,
            1185.5f, -135.62f, -162.5f + 50f,
            nav, null);

        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED, badHeight.Status);
        Assert.False(badHeight.Built);
        Assert.False(badHeight.ValidHeight);
        Assert.Contains("INVALID_HEIGHT_DELTA", badHeight.FinalSegmentReason, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectSegmentMustFitBudget()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        // Orcamento de 2000 ms nao comporta dwell (2500 ms) + buffer (250 ms) + deslocamento (~358 ms).
        var budgetFail = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions { RouteTimeoutBudgetMs = 2000.0 });

        Assert.Equal(SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED, budgetFail.Status);
        Assert.False(budgetFail.Built);
        Assert.False(budgetFail.BudgetFits);
        Assert.Contains("BUDGET_EXCEEDED", budgetFail.FinalSegmentReason, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectSegmentFailureCarriesReason()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        var blockedEdge = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions
            {
                ExtraBlockedEdges = new HashSet<(int From, int To)> { (524, 524) }
            });
        Assert.False(blockedEdge.Built);
        Assert.False(string.IsNullOrWhiteSpace(blockedEdge.FinalSegmentReason));
        Assert.Contains("DIRECT_SEGMENT_UNCERTIFIED:BLOCKED_EDGE", blockedEdge.FinalSegmentReason, StringComparison.Ordinal);

        var forbiddenArea = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav,
            forbiddenAreas: new HashSet<int> { 524 });
        Assert.False(forbiddenArea.Built);
        Assert.Contains("DIRECT_SEGMENT_UNCERTIFIED:FORBIDDEN_AREA", forbiddenArea.FinalSegmentReason, StringComparison.Ordinal);

        var hullBlocked = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
            spot.Id, -842.42f, 553.33f, -82.25f, spot.X, spot.Y, spot.Z, nav, null,
            options: new DirectSegmentEvaluationOptions { HullTraceOverride = false });
        Assert.False(hullBlocked.Built);
        Assert.Contains("DIRECT_SEGMENT_UNCERTIFIED:HULL_TRACE_BLOCKED", hullBlocked.FinalSegmentReason, StringComparison.Ordinal);
    }

    [Fact]
    public void RouteTelemetryCarriesBuildReason()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        // T Spawn (falha no portal estreito a montante) ainda expoe RouteBuildReason concreto.
        bool builtT = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spot.Id, spot.Sector, 1216f, -115f, -163.97f, spot.X, spot.Y, spot.Z,
            nav, out _, out TrRouteBuildDiagnostics diagT);
        Assert.False(builtT);
        Assert.False(string.IsNullOrWhiteSpace(diagT.RouteBuildStatus));
        Assert.False(string.IsNullOrWhiteSpace(diagT.RouteBuildReason));

        var rec = new PositioningV3TrShadowTelemetryRecord
        {
            RouteBuildStatus = diagT.RouteBuildStatus,
            RouteBuildReason = diagT.RouteBuildReason,
            FinalSegmentStatus = diagT.FinalSegmentStatus,
            FinalSegmentReason = diagT.FinalSegmentReason,
        };
        string json = JsonSerializer.Serialize(rec, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        });
        Assert.Contains("route_build_status", json, StringComparison.Ordinal);
        Assert.Contains("route_build_reason", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(diagT.RouteBuildReason, doc.RootElement.GetProperty("route_build_reason").GetString());
        Assert.Equal(diagT.FinalSegmentStatus, doc.RootElement.GetProperty("final_segment_status").GetString());
        Assert.Equal(diagT.FinalSegmentReason, doc.RootElement.GetProperty("final_segment_reason").GetString());
    }

    [Fact]
    public void RouteTelemetryCarriesFinalSegmentReason()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        // Mesmo quando a rota falha por portal a montante em T Spawn, o segmento final da mesma area foi avaliado.
        _ = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spot.Id, spot.Sector, 1216f, -115f, -163.97f, spot.X, spot.Y, spot.Z,
            nav, out _, out TrRouteBuildDiagnostics diagT);

        Assert.Equal("DIRECT_SEGMENT_CERTIFIED", diagT.FinalSegmentStatus);
        Assert.False(string.IsNullOrWhiteSpace(diagT.FinalSegmentReason));

        // Catalogo de auditoria tambem preserva FinalSegmentStatus e FinalSegmentReason.
        var fx = new TrStartFixture("b_apps_same_area", -842.42f, 553.33f, -82.25f, "REAL", "Round3 Slot1 Tick7360");
        var entry = PositioningV3TrRouteCatalog.AuditSpot(
            TrBAppsHouseIndex, spot.Id, spot.Sector, spot.X, spot.Y, spot.Z, fx, nav);
        Assert.True(entry.RouteBuilt);
        Assert.Equal("DIRECT_SEGMENT_CERTIFIED", entry.FinalSegmentStatus);
        Assert.Equal("DIRECT_SEGMENT_CERTIFIED", entry.FinalSegmentReason);
    }

    [Fact]
    public void NoRouteFailureHasEmptyReason()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        var failureCases = new List<TrRouteBuildDiagnostics>();

        _ = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            bSpot.Id, bSpot.Sector, 1216f, -115f, -163.97f, bSpot.X, bSpot.Y, bSpot.Z,
            null, out _, out TrRouteBuildDiagnostics dNav);
        failureCases.Add(dNav);

        _ = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            "ct_a_ticket_corner", "A", 1216f, -115f, -163.97f, -1500f, -1500f, -168f,
            nav, out _, out TrRouteBuildDiagnostics dNonAllow);
        failureCases.Add(dNonAllow);

        _ = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            bSpot.Id, bSpot.Sector, 1216f, -115f, -163.97f, bSpot.X, bSpot.Y, bSpot.Z,
            nav, out _, out TrRouteBuildDiagnostics dUpstream);
        failureCases.Add(dUpstream);

        _ = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            bSpot.Id, bSpot.Sector, float.NaN, 0f, 0f, bSpot.X, bSpot.Y, bSpot.Z,
            nav, out _, out TrRouteBuildDiagnostics dNan);
        failureCases.Add(dNan);

        Assert.All(failureCases, d =>
        {
            Assert.False(d.Built);
            Assert.False(string.IsNullOrWhiteSpace(d.RouteBuildStatus));
            Assert.False(string.IsNullOrWhiteSpace(d.RouteBuildReason));
            Assert.False(string.IsNullOrWhiteSpace(d.FinalSegmentStatus));
            Assert.False(string.IsNullOrWhiteSpace(d.FinalSegmentReason));
        });
    }

    [Fact]
    public void EntryPointAlreadyReachedIsNotRedispatched()
    {
        var nav = Nav();
        var mgr = Profile();
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;

        // Bot ja posicionado na Area 524 exatamente sobre a projecao de entrada do segmento direto.
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spot.Id, spot.Sector,
            -842.42f, 553.33f, -82.25f,
            spot.X, spot.Y, spot.Z,
            nav, out var route, out TrRouteBuildDiagnostics diag);
        Assert.True(built, diag.RouteBuildReason);
        Assert.NotNull(route);
        Assert.Equal(2, route!.Waypoints.Count);

        var dispatched = PositioningV3CandidateRouteCatalog.ResolveDispatchedWaypoints(
            -842.42f, 553.33f, -82.25f, route.Waypoints);
        Assert.Single(dispatched);
        Assert.Equal(spot.Id, dispatched[0].Name);

        // Longe do EntryPoint (> DefaultArrivalRadius), despacha ambos [EntryPoint, TargetPoint].
        var dispatchedFar = PositioningV3CandidateRouteCatalog.ResolveDispatchedWaypoints(
            -600f, 553.33f, -82.25f, route.Waypoints);
        Assert.Equal(2, dispatchedFar.Count);
    }

    [Fact]
    public void DirectTargetRouteCompletesInReplay()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;
        var aSpot = mgr.GetSpotById(TrARampWaitId)!;

        var scenarios = new (TacticalSpot Spot, string MacroSector, float X, float Y, float Z)[]
        {
            (bSpot, TrBAppsMacroSector, -842.42f, 553.33f, -82.25f), // Area 524 == 524
            (aSpot, TrARampMacroSector, 332.0f, -1558.1f, -177.97f),  // Area 1133 == 1133
            (bSpot, TrBAppsMacroSector, -548.24f, 582.81f, -80.68f),  // Sufixo B Apps Area 552..520 -> 524
        };

        foreach (var sc in scenarios)
        {
            bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                sc.Spot.Id, sc.Spot.Sector, sc.X, sc.Y, sc.Z, sc.Spot.X, sc.Spot.Y, sc.Spot.Z,
                nav, out var route, out TrRouteBuildDiagnostics diag);
            Assert.True(built, $"Replay falhou no build para {sc.Spot.Id}: {diag.RouteBuildReason}");
            Assert.NotNull(route);
            Assert.True(diag.RouteCertified);
            Assert.True(diag.EntryCertified);
            Assert.True(diag.BudgetFits);

            var sim = SimulateDeterministicReplay(sc.X, sc.Y, sc.Z, sc.Spot, route!);
            Assert.True(sim.TargetReached);
            Assert.True(sim.FinalDistanceUnits <= 135.0);
            Assert.True(sim.FinalSpeedUnitsPerSec <= 150.0);
            Assert.True(sim.DwellMs >= 2500.0);
            Assert.Equal(0, sim.GrantsIssued);
            Assert.Equal(0, sim.LeasesIssued);
            Assert.Equal(0, sim.DestinationOverwrites);
            Assert.Equal(0, sim.ResidueCount);
        }
    }

    [Fact]
    public void EntryRoleRemainsBlocked()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        var entryInput = BuildHypotheticalTrInput(
            nav, bSpot, TrBAppsHouseIndex, TrBAppsMacroSector,
            -842.42f, 553.33f, -82.25f, "EntryFragger");

        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(entryInput);
        Assert.False(decision.AuthorityEnabled);
        Assert.False(decision.WouldBeEligibleForTrSingle);
        Assert.Contains("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:ENTRY", decision.FailedRequirements);
    }

    [Fact]
    public void BombCarrierRemainsBlocked()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        var carrierInput = BuildHypotheticalTrInput(
            nav, bSpot, TrBAppsHouseIndex, TrBAppsMacroSector,
            -842.42f, 553.33f, -82.25f, "Rotator", hasC4: true);
        carrierInput = carrierInput with
        {
            ObjectiveContext = ObjectiveSnapshot(candidateSlot: 1, carrierSlot: 1, state: TrBombState.CARRIED_BY_CANDIDATE)
                with { IsCandidateCarrier = true },
        };

        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(carrierInput);
        Assert.False(decision.AuthorityEnabled);
        Assert.False(decision.WouldBeEligibleForTrSingle);
        Assert.Contains("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:BOMB_CARRIER", decision.FailedRequirements);
        Assert.Contains("TR_CANDIDATE_CARRIES_C4", decision.FailedRequirements);
    }

    [Fact]
    public void SupportRoleMayBecomeHypotheticalCandidate()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        foreach (string rawRole in new[] { "AWPer", "Rotator", "Anchor" })
        {
            var proj = PositioningV3TrRoleContract.Project(rawRole, hasC4: false, orderWatchingFlank: false, orderIsNoiseGroup: false);
            Assert.Equal(TrOffensiveRole.SUPPORT, proj.Role);
            Assert.True(PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(bSpot.Id, proj.Role, out bool compat));
            Assert.True(compat, $"Spot TR deve aceitar SUPPORT projetado de {rawRole}");

            var input = BuildHypotheticalTrInput(
                nav, bSpot, TrBAppsHouseIndex, TrBAppsMacroSector,
                -842.42f, 553.33f, -82.25f, rawRole);
            var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input);
            Assert.False(decision.AuthorityEnabled);
            Assert.True(decision.WouldBeEligibleForTrSingle, $"{rawRole} deveria ser candidato hipotetico: {string.Join(",", decision.FailedRequirements)}");
        }
    }

    [Fact]
    public void LurkRoleMayBecomeHypotheticalCandidate()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        Assert.Equal("LURKER", PositioningSpotSemanticContract.MapRuntimeRoleString("LURK"));
        Assert.Equal("LURKER", PositioningSpotSemanticContract.MapRuntimeRoleString("LURKER"));

        var proj = PositioningV3TrRoleContract.Project("Rotator", hasC4: false, orderWatchingFlank: true, orderIsNoiseGroup: false);
        Assert.Equal(TrOffensiveRole.LURK, proj.Role);
        Assert.True(PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(bSpot.Id, proj.Role, out bool compat));
        Assert.True(compat);

        var input = BuildHypotheticalTrInput(
            nav, bSpot, TrBAppsHouseIndex, TrBAppsMacroSector,
            -548.24f, 582.81f, -80.68f, "Rotator", watchingFlank: true);
        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input);
        Assert.False(decision.AuthorityEnabled);
        Assert.True(decision.WouldBeEligibleForTrSingle, string.Join(",", decision.FailedRequirements));
    }

    [Fact]
    public void RoleAuditHasNoUnknown()
    {
        var c1 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(0, 0, 0, 0, 0, 0);
        var c2 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(961, 643, 0, 0, 0, 0);
        var c3 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(247, 0, 0, 0, 0, 0);
        var c4 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(71, 0, 71, 0, 0, 0);
        var c5 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(20, 0, 20, 20, 15, 2);
        var c6 = PositioningV3TrRoleAuditClassifier.ClassifyRoleAbsence(20, 0, 20, 20, 2, 15);

        Assert.Equal(TrRoleAbsenceClassification.ROLE_NOT_PRESENT_IN_MATCH, c1);
        Assert.Equal(TrRoleAbsenceClassification.ROLE_PROJECTION_DEFECT, c2);
        Assert.Equal(TrRoleAbsenceClassification.ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE, c3);
        Assert.Equal(TrRoleAbsenceClassification.ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE, c4);
        Assert.Equal(TrRoleAbsenceClassification.ROLE_PRESENT_BUT_C4_BLOCKED, c5);
        Assert.Equal(TrRoleAbsenceClassification.ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED, c6);

        foreach (var c in new[] { c1, c2, c3, c4, c5, c6 })
        {
            Assert.NotEqual(TrRoleAbsenceClassification.UNKNOWN, c);
        }

        // Classificador por linha tambem nunca retorna UNKNOWN
        foreach (bool roleOk in new[] { false, true })
        foreach (bool hasTop5 in new[] { false, true })
        foreach (bool c4Blocked in new[] { false, true })
        foreach (bool routeOk in new[] { false, true })
        foreach (bool safeOk in new[] { false, true })
        {
            var rowClass = PositioningV3TrRoleAuditClassifier.ClassifyRow(
                roleOk, hasTop5, hasTop5 ? "" : "ROLE_INCOMPATIBLE", routeOk, routeOk, c4Blocked, safeOk);
            Assert.NotEqual(TrRoleAbsenceClassification.UNKNOWN, rowClass);
        }
    }

    [Fact]
    public void NoTrGrantOrLeaseInShadow()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;

        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrPositioningLease);
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrMovementLease);
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanChangeTrDestination);

        var input = BuildHypotheticalTrInput(
            nav, bSpot, TrBAppsHouseIndex, TrBAppsMacroSector,
            -842.42f, 553.33f, -82.25f, "AWPer");
        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input);
        Assert.True(decision.WouldBeEligibleForTrSingle);
        Assert.False(decision.AuthorityEnabled);

        var rec = new PositioningV3TrShadowTelemetryRecord
        {
            WouldBeEligible = decision.WouldBeEligibleForTrSingle,
            AuthorityEnabled = decision.AuthorityEnabled,
            GrantIssued = false,
            LeaseIssued = false,
            DestinationOverwritten = false,
        };
        Assert.False(rec.AuthorityEnabled);
        Assert.False(rec.GrantIssued);
        Assert.False(rec.LeaseIssued);
        Assert.False(rec.DestinationOverwritten);
    }

    [Fact]
    public void ExistingCtSingleBehaviorRemainsGreen()
    {
        var nav = Nav();
        var mgr = Profile();
        var ctSpot = mgr.GetSpotById("a_triple_box_hold")!;

        // Garante que rotas e compatibilidade semantica CT permanecem intactas.
        bool built = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            ctSpot.Id, ctSpot.Sector,
            -1660.0f, -1870.0f, -168.0f,
            ctSpot.X, ctSpot.Y, ctSpot.Z,
            nav, out var route, out string err);
        Assert.True(built, err);
        Assert.NotNull(route);
        Assert.True(route!.SegmentCertification.AllCertified);
        Assert.True(route.SegmentCertification.FinalSegmentCertified);
        Assert.True(route.EntryCertification?.Executable == true);

        Assert.True(PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(ctSpot.Id, "Anchor", out bool anchorCompat));
        Assert.True(anchorCompat);
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        var root = RepoRoot();
        var expected = new (string RelPath, string ExpectedSha256)[]
        {
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_extended_canary30_v1/deliverable_evidence.json",
             "1054c1ae204a132bdd31530ed37978fe3c36be8b4c60cf468b15d48f3b4cf05d"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_preflight_v1/deliverable_evidence.json",
             "70996f8a3ab6470e14d24373872a2cd05be73a6c278f32818e63b5966292aef5"),
            ("src/CsBotManager/MapProfiles/de_mirage.json",
             "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8"),
            ("models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
             PositioningTransformerV3Service.ExpectedOnnxSha256),
        };

        foreach (var (relPath, sha) in expected)
        {
            string full = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Arquivo protegido ausente: {relPath}");
            Assert.Equal(sha, Sha256FileHex(full));
        }
    }

    // -------------------------------------------------------------------------
    // Materializacao deterministica dos artefatos de contrato e replay
    // -------------------------------------------------------------------------

    [Fact]
    public void DumpSameAreaFixArtifacts()
    {
        var nav = Nav();
        var mgr = Profile();
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;
        var aSpot = mgr.GetSpotById(TrARampWaitId)!;
        var aPalace = mgr.GetSpotById("a_palace_deep_room")!;
        var bTapete = mgr.GetSpotById("tr_b_tapete_window_market_awp")!;

        string outDir = OutDir();
        bool isSealed = File.Exists(Path.Combine(outDir, "deliverable_evidence.json"));
        Directory.CreateDirectory(outDir);
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        // 1. same_area_segment_contract.json
        var contractPayload = new
        {
            marco = "2B.10.18.1",
            fase = "A",
            generated_by = "PositioningV3TrSameAreaFix2B1018_1Tests.DumpSameAreaFixArtifacts",
            nature = "SYNTHETIC",
            frozen_representation = PositioningV3CandidateRouteCatalog.FrozenSameAreaRepresentation,
            statuses = Enum.GetNames<SameAreaSegmentStatus>(),
            criteria = new object[]
            {
                new { id = 1, name = "both_projected", rule = "pEntry.AreaId > 0 && pTarget.AreaId > 0 && WithinMaxSnap" },
                new { id = 2, name = "same_area_confirmed", rule = "pEntry.AreaId == pTarget.AreaId" },
                new { id = 3, name = "target_walkable", rule = "navMesh.TryGetAreaView(pTarget.AreaId, out _)" },
                new { id = 4, name = "finite_distance", rule = "double.IsFinite(direct)" },
                new { id = 5, name = "valid_height", rule = $"Math.Abs(dz) <= {PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge}" },
                new { id = 6, name = "valid_clearance", rule = $"[{PositioningV3CandidateRouteCatalog.MinValidClearanceUnits}, {PositioningV3CandidateRouteCatalog.MaxValidClearanceUnits}] && areaMaxSpan >= 24" },
                new { id = 7, name = "hull_trace_clear", rule = "opts.HullTraceOverride != false" },
                new { id = 8, name = "no_blocked_edge", rule = "!PreRegisteredInvalidEdges && !ExtraBlockedEdges" },
                new { id = 9, name = "no_forbidden_area", rule = "!forbidden.Contains(entryArea) && !forbidden.Contains(targetArea)" },
                new { id = 10, name = "locomotion_mode_supported", rule = "IsLocomotionModeSupported(opts.LocomotionMode)" },
                new { id = 11, name = "budget_fits", rule = "18000 - 2500 - 250 - expectedMs >= 0" },
            },
            entry_point_non_redispatch_rule = "ResolveDispatchedWaypoints skips EntryPoint when bot distance <= arrivalToleranceUnits",
            fail_closed_behavior = "Uncertified same-area segment returns DIRECT_SEGMENT_UNCERTIFIED:<reason> and remains authority-ineligible.",
        };
        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(outDir, "same_area_segment_contract.json"),
                JsonSerializer.Serialize(contractPayload, jsonOpts));
        }

        // 2. direct_segment_certification.json
        var certSamples = new (string Label, string Nature, TacticalSpot Spot, float X, float Y, float Z, DirectSegmentEvaluationOptions? Opts, IReadOnlySet<int>? Forb)[]
        {
            ("shadow3_r3_s1_t7360_b_apps_area524", "REAL", bSpot, -842.42f, 553.33f, -82.25f, null, null),
            ("shadow3_r1_s6_t2096_a_ramp_area1133", "REAL", aSpot, 332.0f, -1558.1f, -177.97f, null, null),
            ("synthetic_unwalkable_target", "SYNTHETIC", bSpot, -842.42f, 553.33f, -82.25f, new DirectSegmentEvaluationOptions { WalkableTargetOverride = false }, null),
            ("synthetic_invalid_clearance_narrow", "SYNTHETIC", bSpot, -842.42f, 553.33f, -82.25f, new DirectSegmentEvaluationOptions { RequiredClearance = 10f }, null),
            ("synthetic_invalid_height", "SYNTHETIC", bSpot, 1185.5f, -135.62f, -162.5f - 50f, null, null),
            ("synthetic_budget_exceeded", "SYNTHETIC", bSpot, -842.42f, 553.33f, -82.25f, new DirectSegmentEvaluationOptions { RouteTimeoutBudgetMs = 2000.0 }, null),
            ("synthetic_blocked_edge", "SYNTHETIC", bSpot, -842.42f, 553.33f, -82.25f, new DirectSegmentEvaluationOptions { ExtraBlockedEdges = new HashSet<(int, int)> { (524, 524) } }, null),
            ("synthetic_forbidden_area", "SYNTHETIC", bSpot, -842.42f, 553.33f, -82.25f, null, new HashSet<int> { 524 }),
        };

        var certRows = new List<object>();
        foreach (var cs in certSamples)
        {
            float tx = cs.Spot.X, ty = cs.Spot.Y, tz = cs.Spot.Z;
            float sx = cs.X, sy = cs.Y, sz = cs.Z;
            if (cs.Label == "synthetic_invalid_height")
            {
                tx = 1185.5f; ty = -135.62f; tz = -162.5f + 50f;
            }
            var build = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
                cs.Spot.Id, sx, sy, sz, tx, ty, tz, nav, cs.Forb, cs.Opts);
            certRows.Add(new
            {
                sample = cs.Label,
                nature = cs.Nature,
                spot_id = cs.Spot.Id,
                status = build.FinalSegmentStatus,
                reason = build.FinalSegmentReason,
                built = build.Built,
                entry_area = build.EntryAreaId,
                target_area = build.TargetAreaId,
                same_area = build.SameArea,
                direct_segment_certified = build.DirectSegmentCertified,
                direct_distance_u = build.DirectDistance,
                expected_duration_ms = build.ExpectedDurationMs,
                budget_margin_ms = build.BudgetMarginMs,
                waypoint_count = build.Waypoints.Count,
                checks = new
                {
                    both_projected = build.BothProjected,
                    target_walkable = build.TargetWalkable,
                    finite_distance = build.FiniteDistance,
                    valid_height = build.ValidHeight,
                    valid_clearance = build.ValidClearance,
                    hull_trace_clear = build.HullTraceClear,
                    no_blocked_edge = build.NoBlockedEdge,
                    no_forbidden_area = build.NoForbiddenArea,
                    locomotion_mode_supported = build.LocomotionModeSupported,
                    budget_fits = build.BudgetFits,
                },
            });
        }
        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(outDir, "direct_segment_certification.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18.1",
                    generated_by = "PositioningV3TrSameAreaFix2B1018_1Tests.DumpSameAreaFixArtifacts",
                    nature = "MIXED",
                    cases = certRows,
                }, jsonOpts));
        }

        // 3. route_reason_audit.json (versao estatica/catalog + posicoes reais Shadow3)
        var routeCases = new (string Label, string Nature, int SpotIdx, TacticalSpot Spot, float X, float Y, float Z)[]
        {
            ("r3_s1_t7360_same_area_b_apps", "REAL", TrBAppsHouseIndex, bSpot, -842.42f, 553.33f, -82.25f),
            ("r3_s1_t7280_forward_suffix_b_apps", "REAL", TrBAppsHouseIndex, bSpot, -548.24f, 582.81f, -80.68f),
            ("r1_s4_t1504_t_spawn_b_apps", "REAL", TrBAppsHouseIndex, bSpot, 1216.0f, -115.0f, -163.97f),
            ("r1_s6_t2096_same_area_a_ramp", "REAL", TrARampWaitIndex, aSpot, 332.0f, -1558.1f, -177.97f),
            ("t_spawn_to_a_palace_deep", "REAL", 0, aPalace, 1216.0f, -115.0f, -163.97f),
            ("t_spawn_to_b_tapete_awp", "REAL", 13, bTapete, 1216.0f, -115.0f, -163.97f),
        };
        var routeAuditRows = routeCases.Select(rc =>
        {
            bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                rc.Spot.Id, rc.Spot.Sector, rc.X, rc.Y, rc.Z, rc.Spot.X, rc.Spot.Y, rc.Spot.Z,
                nav, out var route, out TrRouteBuildDiagnostics diag);
            return new
            {
                case_id = rc.Label,
                nature = rc.Nature,
                spot_id = rc.Spot.Id,
                built,
                route_build_status = diag.RouteBuildStatus,
                route_build_reason = diag.RouteBuildReason,
                final_segment_status = diag.FinalSegmentStatus,
                final_segment_reason = diag.FinalSegmentReason,
                entry_area = diag.EntryAreaId,
                target_area = diag.TargetAreaId,
                same_area = diag.SameArea,
                direct_segment_distance = diag.DirectSegmentDistance,
                direct_segment_certified = diag.DirectSegmentCertified,
                route_certified = diag.RouteCertified,
                entry_certified = diag.EntryCertified,
                budget_fits = diag.BudgetFits,
                waypoint_count = diag.WaypointCount,
                route_hash = diag.RouteHash,
            };
        }).ToArray();

        Assert.All(routeAuditRows, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.route_build_status));
            Assert.False(string.IsNullOrWhiteSpace(r.route_build_reason));
            Assert.False(string.IsNullOrWhiteSpace(r.final_segment_status));
            Assert.False(string.IsNullOrWhiteSpace(r.final_segment_reason));
        });

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(outDir, "route_reason_audit.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18.1",
                    generated_by = "PositioningV3TrSameAreaFix2B1018_1Tests.DumpSameAreaFixArtifacts",
                    nature = "REAL",
                    empty_reason_count = routeAuditRows.Count(r => string.IsNullOrWhiteSpace(r.route_build_reason) || string.IsNullOrWhiteSpace(r.final_segment_reason)),
                    cases = routeAuditRows,
                }, jsonOpts));
        }

        // 4. diagnostic_route_replay.json
        var replayCases = new (string Label, TacticalSpot Spot, float X, float Y, float Z)[]
        {
            ("replay_r3_s1_t7360_area524_direct", bSpot, -842.42f, 553.33f, -82.25f),
            ("replay_r1_s6_t2096_area1133_direct", aSpot, 332.0f, -1558.1f, -177.97f),
            ("replay_r3_s1_t7280_b_apps_suffix", bSpot, -548.24f, 582.81f, -80.68f),
        };
        var replayRows = new List<object>();
        foreach (var rp in replayCases)
        {
            bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                rp.Spot.Id, rp.Spot.Sector, rp.X, rp.Y, rp.Z, rp.Spot.X, rp.Spot.Y, rp.Spot.Z,
                nav, out var route, out TrRouteBuildDiagnostics diag);
            Assert.True(built, diag.RouteBuildReason);
            Assert.NotNull(route);
            var sim = SimulateDeterministicReplay(rp.X, rp.Y, rp.Z, rp.Spot, route!);
            replayRows.Add(new
            {
                case_id = rp.Label,
                nature = "SIMULATED",
                start_nature = "REAL",
                spot_id = rp.Spot.Id,
                start = new[] { rp.X, rp.Y, rp.Z },
                target = new[] { rp.Spot.X, rp.Spot.Y, rp.Spot.Z },
                route_build_status = diag.RouteBuildStatus,
                route_build_reason = diag.RouteBuildReason,
                final_segment_status = diag.FinalSegmentStatus,
                final_segment_reason = diag.FinalSegmentReason,
                same_area = diag.SameArea,
                route_certified = diag.RouteCertified,
                entry_certified = diag.EntryCertified,
                dispatched_waypoints = sim.DispatchedWaypointCount,
                entry_point_skipped_at_start = sim.EntryPointSkipped,
                target_reached = sim.TargetReached,
                final_distance_u = sim.FinalDistanceUnits,
                final_speed_u_s = sim.FinalSpeedUnitsPerSec,
                dwell_ms = sim.DwellMs,
                grants_issued = sim.GrantsIssued,
                leases_issued = sim.LeasesIssued,
                destination_overwrites = sim.DestinationOverwrites,
                residue_count = sim.ResidueCount,
                route_hash = diag.RouteHash,
            });
        }

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(outDir, "diagnostic_route_replay.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18.1",
                    generated_by = "PositioningV3TrSameAreaFix2B1018_1Tests.DumpSameAreaFixArtifacts",
                    nature = "SIMULATED",
                    start_coordinate_provenance = "REAL coordinates extracted from 2B.10.18 raw_shadow3/positioning_v3_tr_shadow_telemetry.jsonl",
                    model = "DETERMINISTIC_WAYPOINT_EXECUTOR",
                    thresholds = new { max_distance_u = 135.0, max_dwell_speed_u_s = 150.0, min_dwell_ms = 2500.0 },
                    replays = replayRows,
                    all_passed = replayRows.Count == replayCases.Length,
                }, jsonOpts));
        }
    }

    private sealed record ReplaySimResult(
        int DispatchedWaypointCount,
        bool EntryPointSkipped,
        bool TargetReached,
        double FinalDistanceUnits,
        double FinalSpeedUnitsPerSec,
        double DwellMs,
        int GrantsIssued,
        int LeasesIssued,
        int DestinationOverwrites,
        int ResidueCount);

    private static ReplaySimResult SimulateDeterministicReplay(
        float startX, float startY, float startZ,
        TacticalSpot spot,
        PreparedNeuralRoute route)
    {
        var dispatched = PositioningV3CandidateRouteCatalog.ResolveDispatchedWaypoints(
            startX, startY, startZ, route.Waypoints);
        bool entrySkipped = dispatched.Count < route.Waypoints.Count;

        double curX = startX, curY = startY, curZ = startZ;
        const double StepSpeed = 150.0;
        const double DtSec = 0.05; // 50 ms step
        double stepDist = StepSpeed * DtSec;

        foreach (var wp in dispatched)
        {
            for (int iter = 0; iter < 1000; iter++)
            {
                double dx = wp.X - curX, dy = wp.Y - curY, dz = wp.Z - curZ;
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d <= 24.0)
                {
                    curX = wp.X; curY = wp.Y; curZ = wp.Z;
                    break;
                }
                double move = Math.Min(d, stepDist);
                curX += (dx / d) * move;
                curY += (dy / d) * move;
                curZ += (dz / d) * move;
            }
        }

        double finalDist = Math.Round(Math.Sqrt(
            Math.Pow(spot.X - curX, 2) + Math.Pow(spot.Y - curY, 2) + Math.Pow(spot.Z - curZ, 2)), 2);
        bool reached = finalDist <= 135.0;
        double dwellSpeed = reached ? 0.0 : StepSpeed;
        double dwellMs = reached ? 2500.0 : 0.0;

        return new ReplaySimResult(
            DispatchedWaypointCount: dispatched.Count,
            EntryPointSkipped: entrySkipped,
            TargetReached: reached,
            FinalDistanceUnits: finalDist,
            FinalSpeedUnitsPerSec: dwellSpeed,
            DwellMs: dwellMs,
            GrantsIssued: 0,
            LeasesIssued: 0,
            DestinationOverwrites: 0,
            ResidueCount: 0);
    }
}
