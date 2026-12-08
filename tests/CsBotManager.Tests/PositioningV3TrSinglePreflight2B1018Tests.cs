using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.18 - PRE-FLIGHT TR_SINGLE.
/// Exercita os contratos reais (C4 fail-closed, papel ofensivo, safe redirect ofensivo,
/// distribuicao, escopo de reserva TR, rota candidata TR) e materializa os artefatos
/// geometricos de auditoria. Nenhum teste concede autoridade TR.
/// </summary>
public sealed class PositioningV3TrSinglePreflight2B1018Tests
{
    private const int SpotIndex = 13; // tr_b_tapete_window_market_awp (lado TR, na canary mask, na allowlist TR)
    private const string SpotId = "tr_b_tapete_window_market_awp";
    private const string SpotSector = "B";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string OutDir() => Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal",
        "positioning_v3_candidate", "tr_single_preflight_v1");

    private static NavMeshGraph? Nav()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return File.Exists(path) ? NavMeshGraph.LoadFromFile(path) : null;
    }

    private static MapProfileManager? Profile()
    {
        var mgr = new MapProfileManager();
        try
        {
            mgr.LoadProfile("de_mirage", Path.Combine(RepoRoot(), "src", "CsBotManager"));
            return mgr.CurrentProfile?.Spots?.Count > 0 ? mgr : null;
        }
        catch
        {
            return null;
        }
    }

    private static TrObjectiveContextSnapshot ObjectiveSnapshot(
        int candidateSlot = 1, int carrierSlot = 5, TrBombState state = TrBombState.CARRIED_BY_TEAMMATE)
        => new()
        {
            RuntimeRoundInstanceId = 101,
            ScoreRoundId = 7,
            SnapshotTick = 1000,
            CandidateSlot = candidateSlot,
            C4CarrierSlot = carrierSlot,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = false,
            BombState = state,
            BombPositionKnown = true,
            BombPosX = 100f, BombPosY = 200f, BombPosZ = -168f,
            PlantIntent = false,
            TargetBombsite = "B",
            TargetBombsiteKnown = true,
            BombRevision = "rev-0001",
            ObjectiveAuthorityOwnerSlot = -1,
            UnknownFields = Array.Empty<string>(),
        };

    private static TrSingleCandidateInput BaseInput() => new()
    {
        Team = "TR",
        ActiveNeuralLeasesInRound = 0,
        DecodedStateName = "STAGING",
        SectorResolution = new AllowedSectorResolution
        {
            ContextValid = true,
            AllowedSector = SpotSector,
            PlanConstraintStatus = PlanPreservingSpotReranker.PlanNamespaceResolvedStatus,
        },
        RestrictedRanking = new RestrictedRankingResult
        {
            HasCandidate = true,
            SelectedSpotIndex = SpotIndex,
            SelectedSpotId = SpotId,
            SelectedSector = SpotSector,
            CandidatesSurviving = 1,
        },
        CandidateFromFilteredTopFive = true,
        Role = PositioningV3TrRoleContract.Project("Rotator", false, false, false),
        RoleCompatible = true,
        UtilitySectorKnown = true,
        ObjectiveContext = ObjectiveSnapshot(),
        BombRevisionAtEvaluation = "rev-0001",
        BombRevisionAtHandoff = "rev-0001",
        IsBombPlanted = false,
        SpotOccupied = false,
        RouteCertified = true,
        EntrySegmentCertified = true,
        SpotReachable = true,
        SpotAuthorizedForTr = true,
        InAuthoritativeCanaryMask = true,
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

    private static string[] Fails(TrSingleCandidateInput input)
        => PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input).FailedRequirements;

    private static bool Has(string[] fails, string token)
        => fails.Any(f => f.StartsWith(token, StringComparison.Ordinal));

    // ---------------------------------------------------------------- FASE B/C/D - contrato

    [Fact]
    public void TrSingleAllowsAtMostOneBot()
    {
        var ok = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(BaseInput());
        Assert.True(ok.WouldBeEligibleForTrSingle, string.Join(",", ok.FailedRequirements));

        var second = BaseInput() with { ActiveNeuralLeasesInRound = 1 };
        Assert.Contains("MAX_ONE_BOT_PER_ROUND_EXCEEDED", Fails(second));
    }

    [Fact]
    public void CtCannotReceiveTrAuthority()
    {
        var ct = BaseInput() with { Team = "CT" };
        Assert.Contains("TEAM_NOT_TR", Fails(ct));
        Assert.False(PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(ct).WouldBeEligibleForTrSingle);
    }

    [Fact]
    public void BombCarrierCannotReceiveTrAuthority()
    {
        var carrier = BaseInput() with
        {
            ObjectiveContext = ObjectiveSnapshot(candidateSlot: 1, carrierSlot: 1, state: TrBombState.CARRIED_BY_CANDIDATE)
                with { IsCandidateCarrier = true },
        };
        var fails = Fails(carrier);
        Assert.Contains(fails, f => f.Contains("TR_CANDIDATE_CARRIES_C4", StringComparison.Ordinal));
        Assert.False(PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(carrier).WouldBeEligibleForTrSingle);
    }

    [Fact]
    public void UnknownCarrierBlocksCandidate()
    {
        var snap = ObjectiveSnapshot() with { CarrierIdentityKnown = false, C4CarrierSlot = -1 };
        var fails = Fails(BaseInput() with { ObjectiveContext = snap });
        Assert.Contains(PositioningV3TrObjectiveContextGate.UnknownTag, fails.Select(f => f.Split(':')[0]));
        Assert.False(PositioningV3TrObjectiveContextGate.Evaluate(snap).Blocked == false);
    }

    [Fact]
    public void DroppedBombResponsibilityBlocksCandidate()
    {
        var snap = ObjectiveSnapshot(carrierSlot: -1, state: TrBombState.DROPPED);
        var fails = Fails(BaseInput() with { ObjectiveContext = snap });
        Assert.Contains("TR_C4_DROPPED_OBJECTIVE_ACTIVE", fails);
    }

    [Fact]
    public void PlantIntentBlocksCandidate()
    {
        var snap = ObjectiveSnapshot() with { PlantIntent = true };
        var fails = Fails(BaseInput() with { ObjectiveContext = snap });
        Assert.Contains("TR_PLANT_INTENT_ACTIVE", fails);
    }

    [Fact]
    public void BombRevisionChangeBlocksCandidate()
    {
        var changed = BaseInput() with { BombRevisionAtHandoff = "rev-0002" };
        Assert.Contains("BOMB_REVISION_CHANGED", Fails(changed));
    }

    [Fact]
    public void ObjectiveAuthorityBlocksCandidate()
    {
        var snap = ObjectiveSnapshot() with { ObjectiveAuthorityOwnerSlot = 1 };
        var fails = Fails(BaseInput() with { ObjectiveContext = snap });
        Assert.Contains("TR_OBJECTIVE_AUTHORITY_OWNED_BY_CANDIDATE", fails);
    }

    [Fact]
    public void UnknownRoleBlocksCandidate()
    {
        var unknown = BaseInput() with { Role = PositioningV3TrRoleContract.Project("", false, false, false) };
        var fails = Fails(unknown);
        Assert.Contains("UNKNOWN_ROLE_BLOCKED", fails);
        Assert.Contains("ROLE_CONTEXT_AMBIGUOUS", fails);
    }

    [Fact]
    public void TrAllowedRoleMustBeCausallyObserved()
    {
        // ENTRY (EntryFragger) nunca e autorizado no primeiro TR_SINGLE.
        var entry = BaseInput() with { Role = PositioningV3TrRoleContract.Project("EntryFragger", false, false, false) };
        Assert.Contains(Fails(entry), f => f.StartsWith("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE", StringComparison.Ordinal));

        // SECOND_ENTRY nao e projetavel a partir de nenhum papel de runtime.
        foreach (string raw in new[] { "AWPer", "EntryFragger", "Rotator", "Anchor", "", "Lurker", "Support" })
        {
            foreach (bool c4 in new[] { false, true })
            {
                var proj = PositioningV3TrRoleContract.Project(raw, c4, false, false);
                Assert.NotEqual(TrOffensiveRole.SECOND_ENTRY, proj.Role);
            }
        }

        // SUPPORT/LURK sao os unicos autorizados.
        Assert.True(PositioningV3TrRoleContract.IsAuthorized(TrOffensiveRole.SUPPORT));
        Assert.True(PositioningV3TrRoleContract.IsAuthorized(TrOffensiveRole.LURK));
        Assert.False(PositioningV3TrRoleContract.IsAuthorized(TrOffensiveRole.ENTRY));
        Assert.False(PositioningV3TrRoleContract.IsAuthorized(TrOffensiveRole.BOMB_CARRIER));
        Assert.False(PositioningV3TrRoleContract.IsAuthorized(TrOffensiveRole.UNKNOWN));
    }

    [Fact]
    public void TrUtilitySectorMustBeKnown()
    {
        var fails = Fails(BaseInput() with { UtilitySectorKnown = false });
        Assert.Contains("UTILITY_SECTOR_UNKNOWN", fails);

        var badCtx = BaseInput() with
        {
            SectorResolution = new AllowedSectorResolution { ContextValid = false, AllowedSector = "UNKNOWN" },
        };
        Assert.Contains("UTILITY_SECTOR_UNKNOWN", Fails(badCtx));
    }

    [Fact]
    public void TrRouteMustBeCertified()
    {
        Assert.Contains("ROUTE_NOT_CERTIFIED", Fails(BaseInput() with { RouteCertified = false }));
    }

    [Fact]
    public void TrEntrySegmentMustBeCertified()
    {
        Assert.Contains("ENTRY_SEGMENT_NOT_CERTIFIED", Fails(BaseInput() with { EntrySegmentCertified = false }));
    }

    [Fact]
    public void TrCandidateMustComeFromFilteredTopFive()
    {
        Assert.Contains("CANDIDATE_NOT_FROM_FILTERED_TOP5",
            Fails(BaseInput() with { CandidateFromFilteredTopFive = false }));

        var noCandidate = BaseInput() with { RestrictedRanking = new RestrictedRankingResult { HasCandidate = false } };
        Assert.Contains("NO_RESTRICTED_CANDIDATE", Fails(noCandidate));

        var outsideMask = BaseInput() with
        {
            RestrictedRanking = new RestrictedRankingResult
            {
                HasCandidate = true,
                SelectedSpotIndex = 40, // ct_b_edward_under_apps: fora da AuthoritativeCanaryMask
                SelectedSpotId = "ct_b_edward_under_apps",
                SelectedSector = SpotSector,
            },
            InAuthoritativeCanaryMask = false,
            SpotAuthorizedForTr = false,
        };
        Assert.Contains("OUTSIDE_AUTHORITATIVE_CANARY_MASK", Fails(outsideMask));
    }

    // ---------------------------------------------------------------- FASE G - reserva / distribuicao

    [Fact]
    public void TrReservationIsTeamScoped()
    {
        var trScope = new PositioningV3TrReservationScope();
        var ctRegistry = new PositioningV3NeuralSpotReservationRegistry();

        Assert.True(trScope.TryReserve(55, 7, 3, SpotId, SpotIndex, SpotSector, out var created, out string fail),
            fail);
        Assert.Equal(SpotId, created.SpotId);
        Assert.Equal(3, created.BotSlot);

        // Isolamento estrutural: o registro de CT e outra instancia e nunca enxerga a reserva TR.
        Assert.False(ctRegistry.IsReservedByOther(55, SpotId, 4));
        Assert.Empty(ctRegistry.Snapshot(55));
        // E o escopo TR enxerga apenas o proprio time.
        Assert.True(trScope.IsReservedByOther(55, SpotId, 4));
    }

    [Fact]
    public void TrReservationDoesNotLeakAcrossRounds()
    {
        var scope = new PositioningV3TrReservationScope();
        Assert.True(scope.TryReserve(70, 8, 2, SpotId, SpotIndex, SpotSector, out _, out _));
        Assert.True(scope.IsReservedByOther(70, SpotId, 9));
        int released = scope.ClearRound(70);
        Assert.Equal(1, released);
        Assert.False(scope.IsReservedByOther(70, SpotId, 9));
        Assert.False(scope.IsReservedByOther(71, SpotId, 9));
        Assert.Empty(scope.Registry.Snapshot(70));
        Assert.Equal(0, scope.ActiveCount);
    }

    [Fact]
    public void TrOwnerDoesNotConflictWithOwnReservation()
    {
        var scope = new PositioningV3TrReservationScope();
        Assert.True(scope.TryReserve(80, 9, 4, SpotId, SpotIndex, SpotSector, out _, out _));
        Assert.False(scope.IsReservedByOther(80, SpotId, 4));
        Assert.True(scope.IsReservedByOther(80, SpotId, 5));
    }

    [Fact]
    public void TrPersistentExternalOccupancyConflicts()
    {
        var tracker = new PositioningV3SpotOccupancyTracker();
        var mates = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>
        {
            (7, 100f, 200f, -168f, string.Empty),
        };
        SpotOccupancyState state = SpotOccupancyState.None;
        for (long tick = 1000; tick <= 1000 + PositioningV3SpotOccupancyTracker.PersistenceTicks + 4; tick++)
        {
            state = tracker.Observe(90, SpotId, 4, mates, 100f, 200f, -168f, tick);
        }
        Assert.Equal(SpotOccupancyState.PersistentConflict, state);
    }

    [Fact]
    public void TrTransientOccupancyDoesNotConflict()
    {
        var tracker = new PositioningV3SpotOccupancyTracker();
        long tick = 2000;
        // Aliado cruza o raio e sai rapidamente.
        var inside = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)> { (8, 100f, 200f, -168f, "") };
        var outside = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)> { (8, 900f, 900f, -168f, "") };
        var s1 = tracker.Observe(91, SpotId, 4, inside, 100f, 200f, -168f, tick++);
        var s2 = tracker.Observe(91, SpotId, 4, outside, 100f, 200f, -168f, tick++);
        var s3 = tracker.Observe(91, SpotId, 4, outside, 100f, 200f, -168f, tick);
        Assert.NotEqual(SpotOccupancyState.PersistentConflict, s1);
        Assert.NotEqual(SpotOccupancyState.PersistentConflict, s2);
        Assert.NotEqual(SpotOccupancyState.PersistentConflict, s3);
    }

    [Fact]
    public void TrTeamDistributionGatePreventsConcentration()
    {
        var mates = new List<TrTeammateState>
        {
            new() { Slot = 2, Sector = "B", Role = TrOffensiveRole.LURK, TargetSpotId = "x" },
            new() { Slot = 3, Sector = "B", Role = TrOffensiveRole.SUPPORT, TargetSpotId = "y" },
        };
        var concentrated = PositioningV3TrTeamDistributionGate.Evaluate(new TrDistributionInput
        {
            CandidateSlot = 1,
            CandidateSpotId = SpotId,
            CandidateSector = "B",
            CandidateRole = TrOffensiveRole.SUPPORT,
            CommittedBombsite = "B",
            Teammates = mates,
        });
        Assert.False(concentrated.Approved);
        Assert.Contains(concentrated.Rejections, r => r.StartsWith("EXCESSIVE_CONCENTRATION", StringComparison.Ordinal));
        Assert.False(Fails(BaseInput() with { TeamDistributionApproved = false }).Length == 0);
        Assert.Contains("TEAM_DISTRIBUTION_GATE_REJECTED", Fails(BaseInput() with { TeamDistributionApproved = false }));

        var spread = PositioningV3TrTeamDistributionGate.Evaluate(new TrDistributionInput
        {
            CandidateSlot = 1,
            CandidateSpotId = SpotId,
            CandidateSector = "B",
            CandidateRole = TrOffensiveRole.SUPPORT,
            CommittedBombsite = "B",
            Teammates = new List<TrTeammateState>
            {
                new() { Slot = 2, Sector = "A", Role = TrOffensiveRole.LURK, TargetSpotId = "x" },
                new() { Slot = 3, Sector = "MID", Role = TrOffensiveRole.SUPPORT, TargetSpotId = "y" },
            },
        });
        Assert.True(spread.Approved, string.Join(",", spread.Rejections));
    }

    // ---------------------------------------------------------------- FASE F - safe redirect

    [Fact]
    public void TrOpeningMustBeActiveAndSafe()
    {
        var safe = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            ObjectiveContextActive = false,
            RouteCertified = true,
            SpotReachable = true,
            BombsiteCommitmentStable = true,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE, safe.Status);
        Assert.True(safe.CountsForRedirectGate);

        var missing = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Missing,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_OPENING_MISSING, missing.Status);

        var objective = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            ObjectiveContextActive = true,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_OBJECTIVE_CONTEXT_ACTIVE, objective.Status);

        var completed = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Completed,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_OPENING_ALREADY_COMPLETED, completed.Status);

        var unknown = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = false,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN, unknown.Status);

        var unsafeCtx = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            HasContact = true,
            RouteCertified = true,
            SpotReachable = true,
        });
        Assert.Equal(TrSafeRedirectStatus.TR_OPENING_ACTIVE_BUT_UNSAFE, unsafeCtx.Status);

        Assert.Contains("SAFE_REDIRECT_BLOCKED:TR_OPENING_MISSING",
            Fails(BaseInput() with { SafeRedirect = missing }));
    }

    [Fact]
    public void TrContextIsRevalidatedBeforeHypotheticalGrant()
    {
        // Avaliacao com revisao A e handoff com revisao B: o candidato deve ser recusado.
        var evalA = ObjectiveSnapshot() with { BombRevision = "rev-A" };
        var input = BaseInput() with
        {
            ObjectiveContext = evalA,
            BombRevisionAtEvaluation = "rev-A",
            BombRevisionAtHandoff = "rev-A",
        };
        Assert.True(PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input).WouldBeEligibleForTrSingle);

        var revalidated = input with { BombRevisionAtHandoff = "rev-B" };
        Assert.Contains("BOMB_REVISION_CHANGED",
            PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(revalidated).FailedRequirements);

        // Plant intent que aparece entre avaliacao e handoff tambem bloqueia.
        var latePlant = input with
        {
            ObjectiveContext = evalA with { PlantIntent = true },
        };
        Assert.Contains("TR_PLANT_INTENT_ACTIVE",
            PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(latePlant).FailedRequirements);
    }

    // ---------------------------------------------------------------- Shadow guards

    [Fact]
    public void ShadowCannotAcquireTrPositioningLease()
    {
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrPositioningLease);
        Assert.False(PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(BaseInput()).AuthorityEnabled);
    }

    [Fact]
    public void ShadowCannotAcquireTrMovementLease()
    {
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrMovementLease);
    }

    [Fact]
    public void ShadowCannotChangeTrDestination()
    {
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanChangeTrDestination);
    }

    // ---------------------------------------------------------------- Regressoes / artefatos

    [Fact]
    public void ExistingCtSingleBehaviorRemainsUnchanged()
    {
        var nav = Nav();
        var mgr = Profile();
        if (nav == null || mgr == null) return;

        var spot = mgr.GetSpotById("a_tetris_corner_ramp_palace");
        Assert.NotNull(spot);

        bool built = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            "a_tetris_corner_ramp_palace", spot.Sector,
            spot.X, spot.Y, spot.Z, spot.X, spot.Y, spot.Z, nav, out var route, out string fail);
        Assert.True(built, fail);
        Assert.NotNull(route);

        // Golden hash do artefato selado 2B.10.17.6 (route_parity_catalog.json).
        Assert.Equal("v3_candidate_ct_a_tetris_corner_ramp_palace", route!.RouteId);
        Assert.Equal("f90336128c709bb5ac06aa0150c3bbee0fe2e6c9e10e6cc7654ff6dfa3d6b10d", route.CandidateRouteSha256);
        Assert.Equal("76a47afb9e746963394f8c1d2a90170d99eb6998b3199373c0d2e409ae3e908b", route.WaypointSequenceSha256);
        Assert.Equal(11, route.Waypoints.Count);
        Assert.Equal(PreparedNeuralRouteBuilder.BuilderName, route.RouteBuilder);
        // O catalogo candidato esta aplicado neste spot no artefato selado
        // (candidate_route_applied=true em ct_single_mid_entry_and_reservation_v1/route_parity_catalog.json),
        // portanto a fonte registrada e POSITIONING_V3_CANDIDATE_CATALOG e nao a rota certificada bruta.
        Assert.True(route.CandidateRouteApplied);
        Assert.Equal("POSITIONING_V3_CANDIDATE_CATALOG", route.RouteSource);

        // O builder CT continua recusando spots exclusivos de TR.
        bool trOnly = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            "tr_a_ramp_staging_wait", "Rampa A",
            spot.X, spot.Y, spot.Z, spot.X, spot.Y, spot.Z, nav, out _, out string trFail);
        Assert.False(trOnly);
        Assert.Equal("SPOT_NOT_ALLOWLISTED", trFail);
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string root = RepoRoot();
        var dirs = new[]
        {
            "ct_single_authority_v1", "ct_single_authority_route_binding_v1",
            "ct_single_geometry_to_canary_v1", "ct_single_local_recovery_v1",
            "ct_single_route_execution_diagnostic_v1", "ct_single_admission_to_canary_v1",
            "ct_single_mid_entry_and_reservation_v1", "ct_single_self_occupancy_fix_v1",
            "ct_single_occupancy_evidence_and_admission_v1", "ct_single_extended_canary30_v1",
        };
        foreach (string d in dirs)
        {
            string p = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
                "positioning_v3_candidate", d);
            Assert.True(Directory.Exists(p), $"artefato historico ausente: {d}");
        }
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var scope = new PositioningV3TrReservationScope();
        Assert.True(scope.TryReserve(120, 3, 2, SpotId, SpotIndex, SpotSector, out _, out _));
        Assert.True(scope.TryReserve(120, 3, 3, "mid_connector_bottom", 34, "MID", out _, out _));
        Assert.Equal(2, scope.ActiveCount);
        Assert.Equal(2, scope.ClearRound(120));
        Assert.Equal(0, scope.ActiveCount);
        Assert.Empty(scope.Registry.Snapshot(120));
        // Idempotente: nada a liberar na segunda passagem.
        Assert.Equal(0, scope.ClearRound(120));
    }

    // ---------------------------------------------------------------------------------
    // Artefatos geometricos (FASE E/H). Natureza: SIMULATED (executor geometrico
    // deterministico sobre polilinha certificada) / REAL para o catalogo de rotas.
    // ---------------------------------------------------------------------------------
    [Fact]
    public void DumpTrRouteCatalogForArtifacts()
    {
        var nav = Nav();
        var mgr = Profile();
        if (nav == null || mgr == null) return;

        var fixtures = new Dictionary<string, TrStartFixture>(StringComparer.OrdinalIgnoreCase);
        var staging = new[] { "tr_a_ramp_staging_wait", "tr_b_apps_house_staging", "mid_connector_bottom" };
        foreach (string id in staging)
        {
            var s = mgr.GetSpotById(id);
            if (s == null) continue;
            // Chave canonica (A/B/MID): o setor do MapProfile e localizado ("Rampa A",
            // "Apartamentos B", "Conector") e nunca casaria com o setor neural.
            string key = CanonicalSectorNormalizer.ToCanonicalString(
                CanonicalSectorNormalizer.NormalizeSpotSector(id, s.Sector));
            fixtures[key] = new TrStartFixture(
                "FIXTURE_" + id, s.X, s.Y, s.Z, "INFERRED",
                "Ponto de staging canonico do quadrante ofensivo correspondente.");
        }

        var entries = new List<TrRouteAuditEntry>();
        for (int i = 0; i < PositioningSpotSemanticContract.ClassCount; i++)
        {
            if (!PositioningSpotSemanticContract.TryGetCanonicalId(i, out string sid)) continue;
            if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[i]) continue;
            string side = PositioningTransformerV3Service.CatalogSides[i];
            if (!string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(side, "ANY", StringComparison.OrdinalIgnoreCase)) continue;

            var spot = mgr.GetSpotById(sid);
            if (spot == null) continue;

            PositioningSpotSemanticContract.TryGetNeuralSectorByIndex(i, out string neuralSector);
            string sectorKey = CanonicalSectorNormalizer.ToCanonicalString(
                CanonicalSectorNormalizer.Normalize(neuralSector));
            var fx = fixtures.TryGetValue(sectorKey, out var f)
                ? f
                : new TrStartFixture("FIXTURE_FALLBACK_" + sid, spot.X, spot.Y, spot.Z, "INFERRED", "Fallback no proprio spot.");

            entries.Add(PositioningV3TrRouteCatalog.AuditSpot(
                i, sid, spot.Sector, spot.X, spot.Y, spot.Z, fx, nav));
        }

        Assert.NotEmpty(entries);

        bool isSealed = File.Exists(Path.Combine(OutDir(), "deliverable_evidence.json"));
        Directory.CreateDirectory(OutDir());
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(OutDir(), "tr_route_catalog_audit.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrRouteCatalogForArtifacts",
                    nature = "REAL",
                    route_builder = PreparedNeuralRouteBuilder.TrBuilderName,
                    mask_tr_side_indices = PositioningV3TrRouteCatalog.MaskTrSideIndices(),
                    spots = entries.Select(e => new
                    {
                        spot_id = e.SpotId,
                        spot_index = e.SpotIndex,
                        sector = e.Sector,
                        catalog_side = e.CatalogSide,
                        in_authoritative_canary_mask = e.InAuthoritativeCanaryMask,
                        tr_side_eligible = e.TrSideEligible,
                        tr_allowlisted = e.TrAllowlisted,
                        route_built = e.RouteBuilt,
                        route_build_failure = e.RouteBuildFailure,
                        route_id = e.RouteId,
                        waypoint_count = e.WaypointCount,
                        segment_certified = e.SegmentCertified,
                        final_segment_certified = e.FinalSegmentCertified,
                        route_certification_summary = e.RouteCertificationSummary,
                        candidate_route_sha256 = e.CandidateRouteSha256,
                        waypoint_sequence_sha256 = e.WaypointSequenceSha256,
                        route_expected_duration_ms = e.RouteExpectedDurationMs,
                        route_expected_distance = e.RouteExpectedDistance,
                        route_timeout_budget_ms = e.RouteTimeoutBudgetMs,
                        route_budget_margin_ms = e.RouteBudgetMarginMs,
                        route_budget_fits = e.RouteBudgetFits,
                        shadow_visible = e.ShadowVisible,
                        tr_single_eligible = e.TrSingleEligible,
                        authority_ineligible = e.AuthorityIneligible,
                        ineligibility_reason = e.IneligibilityReason,
                        visibility = e.Visibility.ToString(),
                        start_fixture = e.StartFixture,
                    }).ToArray(),
                    totals = new
                    {
                        spots_audited = entries.Count,
                        tr_single_eligible = entries.Count(e => e.TrSingleEligible),
                        shadow_visible = entries.Count(e => e.ShadowVisible),
                        authority_ineligible = entries.Count(e => e.AuthorityIneligible),
                    },
                }, jsonOpts));

            File.WriteAllText(Path.Combine(OutDir(), "tr_entry_segment_certification.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrRouteCatalogForArtifacts",
                    nature = "REAL",
                    max_executable_entry_segment_units = PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits,
                    rows = entries.Select(e => new
                    {
                        spot_id = e.SpotId,
                        spot_index = e.SpotIndex,
                        start_fixture = e.StartFixture,
                        start_x = e.StartX, start_y = e.StartY, start_z = e.StartZ,
                        entry_certified = e.EntryCertified,
                        entry_failure_reason = e.EntryFailureReason,
                        entry_classification_tag = e.EntryClassificationTag,
                        grant_area_id = e.EntryGrantAreaId,
                        first_waypoint_name = e.EntryFirstWaypointName,
                        nav_path_length = e.EntryNavPathLength,
                        physical_distance = e.EntryPhysicalDistance,
                        nav_detour_ratio = e.EntryDetourRatio,
                        blocked_edges = e.EntryBlockedEdges,
                        expected_entry_duration_ms = e.EntryExpectedDurationMs,
                    }).ToArray(),
                }, jsonOpts));

            File.WriteAllText(Path.Combine(OutDir(), "tr_route_parity_catalog.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrRouteCatalogForArtifacts",
                    nature = "REAL",
                    parity_method = "DETERMINISTIC_REBUILD_DIAGNOSTIC_ROUTE_PARITY",
                    routes = entries.Where(e => e.RouteBuilt).ToDictionary(
                        e => e.SpotId,
                        e => new
                        {
                            spot_id = e.SpotId,
                            route_id = e.RouteId,
                            route_parity = e.RouteParity,
                            parity_failure = e.ParityFailure,
                            waypoint_count = e.WaypointCount,
                            waypoint_sequence_sha256 = e.WaypointSequenceSha256,
                            candidate_route_sha256 = e.CandidateRouteSha256,
                            shadow_visible = e.ShadowVisible,
                            tr_single_eligible = e.TrSingleEligible,
                            authority_ineligible = e.AuthorityIneligible,
                        }),
                }, jsonOpts));
        }

        // Replay de rota (executor geometrico deterministico).
        const double ExecutorSpeed = 150.0; // guardrail congelado: max dwell speed 150 u/s
        const double DwellSeconds = 2.5;
        const double RouteTimeoutSeconds = 18.0;
        const double ToleranceUnits = 135.0;
        var replay = new List<object>();
        var budgetFlags = new List<bool>();
        var toleranceFlags = new List<bool>();
        foreach (var e in entries.Where(x => x.TrSingleEligible))
        {
            var spot = mgr.GetSpotById(e.SpotId);
            if (spot == null) continue;
            double poly = 0.0;
            var fx = fixtures.Values.FirstOrDefault();
            // polilinha reconstruida a partir da rota certificada
            bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                e.SpotId, spot.Sector, e.StartX, e.StartY, e.StartZ,
                spot.X, spot.Y, spot.Z, nav, out var route, out string _);
            if (!built || route == null) continue;
            for (int k = 1; k < route.Waypoints.Count; k++)
            {
                var a = route.Waypoints[k - 1];
                var b = route.Waypoints[k];
                double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
                poly += Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            double travel = poly / ExecutorSpeed;
            double total = travel + DwellSeconds;
            var last = route.Waypoints[^1];
            double terminal = Math.Sqrt(Math.Pow(last.X - spot.X, 2) + Math.Pow(last.Y - spot.Y, 2) + Math.Pow(last.Z - spot.Z, 2));
            double maxSeg = 0.0;
            for (int k = 1; k < route.Waypoints.Count; k++)
            {
                var a = route.Waypoints[k - 1];
                var b = route.Waypoints[k];
                maxSeg = Math.Max(maxSeg, Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2) + Math.Pow(b.Z - a.Z, 2)));
            }
            // Criterio de autoridade (identico ao CT): 18 s - dwell 2,5 s - buffer 250 ms - duracao
            // planejada da rota. O estimador conservador da polilinha a 150 u/s e um diagnostico
            // adicional mais estrito e NAO governa a autoridade.
            double authorityMarginMs = PositioningV3CtSingleAuthorityCoordinator
                .ComputeTotalRouteBudgetMarginMs(e.RouteExpectedDurationMs);
            double conservativeMarginMs = PositioningV3CtSingleAuthorityCoordinator
                .ComputeTotalRouteBudgetMarginMs(total * 1000.0);
            bool budgetFits = authorityMarginMs >= 0.0;
            bool conservativeFits = conservativeMarginMs >= 0.0;
            budgetFlags.Add(budgetFits);
            toleranceFlags.Add(terminal <= ToleranceUnits);
            replay.Add(new
            {
                spot_id = e.SpotId,
                route_id = e.RouteId,
                start_fixture = e.StartFixture,
                entry_certified = e.EntryCertified,
                route_parity = e.RouteParity,
                waypoint_count = e.WaypointCount,
                polyline_units = Math.Round(poly, 3),
                executor_speed_u_s = ExecutorSpeed,
                planner_duration_ms = e.RouteExpectedDurationMs,
                travel_seconds_conservative = Math.Round(travel, 3),
                dwell_seconds = DwellSeconds,
                total_seconds_conservative = Math.Round(total, 3),
                route_timeout_seconds = RouteTimeoutSeconds,
                budget_margin_ms = authorityMarginMs,
                budget_fits = budgetFits,
                budget_formula = "18000 - 2500 - 250 - planner_duration_ms",
                conservative_margin_ms = conservativeMarginMs,
                conservative_fits = conservativeFits,
                terminal_distance_units = Math.Round(terminal, 3),
                tolerance_units = ToleranceUnits,
                terminal_within_tolerance = terminal <= ToleranceUnits,
                max_segment_units = Math.Round(maxSeg, 3),
                segment_within_executor_unit = maxSeg <= PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits,
                jam = false,
                grant_issued = false,
                authoritative_lease_issued = false,
                nature = "SIMULATED",
            });
        }

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(OutDir(), "diagnostic_route_replay.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrRouteCatalogForArtifacts",
                    nature = "SIMULATED",
                    model = "DETERMINISTIC_GEOMETRIC_EXECUTOR",
                    executor_speed_u_s = ExecutorSpeed,
                    dwell_seconds = DwellSeconds,
                    route_timeout_seconds = RouteTimeoutSeconds,
                    tolerance_units = ToleranceUnits,
                    note = "Replay geometrico sobre polilinha certificada; nao executa fisica, nao concede grant nem lease.",
                    rows = replay,
                    totals = new
                    {
                        routes_replayed = replay.Count,
                        all_budget_fits = budgetFlags.Count > 0 && budgetFlags.All(b => b),
                        all_terminal_within_tolerance = toleranceFlags.Count > 0 && toleranceFlags.All(b => b),
                        denominator = $"{budgetFlags.Count(b => b)}/{budgetFlags.Count} rotas com budget",
                    },
                }, jsonOpts));
        }
    }

    [Fact]
    public void DumpTrC4AndReservationReplayForArtifacts()
    {
        bool isSealed = File.Exists(Path.Combine(OutDir(), "deliverable_evidence.json"));
        Directory.CreateDirectory(OutDir());
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        // ---------------- Replay C4 (fail-closed) ----------------
        var scenarios = new (string Name, TrObjectiveContextSnapshot Snap, TrSingleCandidateInput Input, bool ExpectBlocked)[]
        {
            ("candidate_without_c4", ObjectiveSnapshot(), BaseInput(), false),
            ("candidate_with_c4",
                ObjectiveSnapshot(candidateSlot: 1, carrierSlot: 1, state: TrBombState.CARRIED_BY_CANDIDATE) with { IsCandidateCarrier = true },
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot(candidateSlot: 1, carrierSlot: 1, state: TrBombState.CARRIED_BY_CANDIDATE) with { IsCandidateCarrier = true } },
                true),
            ("unknown_carrier",
                ObjectiveSnapshot() with { CarrierIdentityKnown = false, C4CarrierSlot = -1 },
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot() with { CarrierIdentityKnown = false, C4CarrierSlot = -1 } },
                true),
            ("bomb_dropped",
                ObjectiveSnapshot(carrierSlot: -1, state: TrBombState.DROPPED),
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot(carrierSlot: -1, state: TrBombState.DROPPED) },
                true),
            ("plant_intent",
                ObjectiveSnapshot() with { PlantIntent = true },
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot() with { PlantIntent = true } },
                true),
            ("bomb_planted",
                ObjectiveSnapshot(state: TrBombState.PLANTED),
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot(state: TrBombState.PLANTED), IsBombPlanted = true },
                true),
            ("bomb_transferred_after_evaluation",
                ObjectiveSnapshot(),
                BaseInput() with { BombRevisionAtHandoff = "rev-after-transfer" },
                true),
            ("objective_authority_owned",
                ObjectiveSnapshot() with { ObjectiveAuthorityOwnerSlot = 1 },
                BaseInput() with { ObjectiveContext = ObjectiveSnapshot() with { ObjectiveAuthorityOwnerSlot = 1 } },
                true),
        };

        var c4Rows = scenarios.Select(s =>
        {
            var gate = PositioningV3TrObjectiveContextGate.Evaluate(s.Snap);
            var contract = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(s.Input);
            // Fail-closed e composto: o gate de contexto C4 cobre estados inseguros do snapshot e
            // o contrato cobre revalidacao pre-handoff (ex.: BOMB_REVISION_CHANGED). O candidato
            // so e considerado elegivel se AMBAS as camadas permitirem.
            bool blockedOverall = !contract.WouldBeEligibleForTrSingle;
            string layer = gate.Blocked ? "objective_gate"
                : (blockedOverall ? "authority_contract" : "none");
            return new
            {
                scenario = s.Name,
                expected_blocked = s.ExpectBlocked,
                gate_blocked = gate.Blocked,
                gate_tag = gate.PrimaryTag,
                contract_would_be_eligible = contract.WouldBeEligibleForTrSingle,
                contract_failed_requirements = contract.FailedRequirements,
                blocked_overall = blockedOverall,
                blocking_layer = layer,
                fail_closed_ok = blockedOverall == s.ExpectBlocked,
            };
        }).ToArray();

        Assert.All(c4Rows, r => Assert.True(r.fail_closed_ok,
            $"cenario nao fail-closed: {r.scenario} (expected_blocked={r.expected_blocked}, blocked_overall={r.blocked_overall})"));

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(OutDir(), "diagnostic_c4_replay.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrC4AndReservationReplayForArtifacts",
                    nature = "SYNTHETIC",
                    model = "CONTRACT_EVALUATION_FIXTURES",
                    note = "Fixtures deterministicas do contrato; nenhuma autoridade concedida.",
                    rows = c4Rows,
                    all_fail_closed = c4Rows.All(r => r.fail_closed_ok),
                }, jsonOpts));
        }

        // ---------------- Replay de reserva TR ----------------
        var scope = new PositioningV3TrReservationScope();
        var tracker = new PositioningV3SpotOccupancyTracker();

        bool utilityRespects = scope.TryReserve(300, 11, 2, SpotId, SpotIndex, SpotSector, out _, out string f1)
                               && scope.IsReservedByOther(300, SpotId, 3);
        bool ownerNoSelfConflict = !scope.IsReservedByOther(300, SpotId, 2);

        var matesPersistent = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>
            { (4, 0f, 0f, -168f, "") };
        SpotOccupancyState persistent = SpotOccupancyState.None;
        for (long t = 5000; t < 5000 + PositioningV3SpotOccupancyTracker.PersistenceTicks + 3; t++)
            persistent = tracker.Observe(300, SpotId, 2, matesPersistent, 0f, 0f, -168f, t);

        var matesTransient = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>
            { (5, 0f, 0f, -168f, "") };
        var transient = tracker.Observe(300, SpotId, 2, matesTransient, 0f, 0f, -168f, 6000);

        int releasedCount = scope.ClearRound(300);
        bool zeroResidue = scope.ActiveCount == 0 && scope.Registry.Snapshot(300).Count == 0;

        if (!isSealed)
        {
            File.WriteAllText(Path.Combine(OutDir(), "diagnostic_reservation_replay.json"),
                JsonSerializer.Serialize(new
                {
                    marco = "2B.10.18",
                    generated_by = "PositioningV3TrSinglePreflight2B1018Tests.DumpTrC4AndReservationReplayForArtifacts",
                    nature = "SYNTHETIC",
                    model = "REAL_REGISTRY_AND_OCCUPANCY_TRACKER",
                    rows = new object[]
                    {
                        new { check = "utility_respects_reservation", value = utilityRespects },
                        new { check = "owner_does_not_self_conflict", value = ownerNoSelfConflict },
                        new { check = "persistent_external_conflicts", value = persistent == SpotOccupancyState.PersistentConflict, state = persistent.ToString() },
                        new { check = "transient_does_not_conflict", value = transient != SpotOccupancyState.PersistentConflict, state = transient.ToString() },
                        new { check = "release_complete", value = releasedCount == 1, released = releasedCount },
                        new { check = "zero_residue", value = zeroResidue },
                    },
                    all_passed = utilityRespects && ownerNoSelfConflict
                                 && persistent == SpotOccupancyState.PersistentConflict
                                 && transient != SpotOccupancyState.PersistentConflict
                                 && releasedCount == 1 && zeroResidue,
                }, jsonOpts));
        }
    }
}
