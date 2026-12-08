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
/// 32 testes obrigatórios do Marco 2B.10.17.2 (§8: 25 testes + 7 incorporações obrigatórias).
/// </summary>
public sealed class PositioningV3CanonicalSectorFix2B1017_2Tests
{
    private sealed class MockBackend : IAuthorityHandoffBackend
    {
        public int ActiveMovementOwnerCount { get; private set; } = 1;
        public int MaxOverlap { get; private set; } = 1;
        public List<string> CallLog { get; } = new();

        public bool HasActiveMovementOwnerConflict(int botSlot) => ActiveMovementOwnerCount > 0;
        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }
        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            CallLog.Add("RELEASE_UTILITY");
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            ActiveMovementOwnerCount = 0;
            return true;
        }
        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => ActiveMovementOwnerCount == 0;
        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            CallLog.Add("ACQUIRE_POS");
            leaseId = $"pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }
        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            CallLog.Add("START_NEURAL_ROUTE");
            ActiveMovementOwnerCount++;
            MaxOverlap = Math.Max(MaxOverlap, ActiveMovementOwnerCount);
            routeId = neuralSpot;
            return true;
        }
        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            CallLog.Add($"RELEASE_NEURAL:{reason}");
            ActiveMovementOwnerCount = 0;
            return true;
        }
        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("RESUME_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }
        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("REPLAN_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static (PositioningV3ShadowPrediction Pred, PlanPreservingRerankReport Rerank, SafeRedirectEvaluation Safe, UtilityFallbackSnapshot Snap) BuildValidBInputs()
    {
        int spotIdx = Array.IndexOf(PositioningSpotSemanticContract.CanonicalSpotIds, "b_short_pillar_bomb_control");
        Assert.True(spotIdx >= 0);

        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[0] = 10f; // TRANSIT
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[1] = 6f; // B
        var spL = Enumerable.Repeat(-2f, PositioningTransformerV3Service.SpotCount).ToArray();
        spL[spotIdx] = 12f;

        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);

        int n = PositioningTransformerV3Service.SpotCount;
        var compat = Enumerable.Repeat(true, n).ToArray();
        var occ = new bool[n];
        var cert = Enumerable.Repeat(true, n).ToArray();
        var reach = Enumerable.Repeat(true, n).ToArray();

        var rerank = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanResolvedSector = "Bombsite B", // Testa fronteira canonica misturando B e Bombsite B!
            PlanNamespaceResolved = true,
            RoleCompatibleBySpot = compat,
            SpotOccupiedBySpot = occ,
            RouteCertifiedBySpot = cert,
            SpotReachableBySpot = reach
        });

        var safe = new SafeRedirectEvaluation
        {
            Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
            SafeToRedirect = true
        };

        var snap = new UtilityFallbackSnapshot
        {
            UtilitySector = "B",
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            UtilitySpot = "b_site_default_plant_box",
            RouteId = "r1_util_b",
            WaypointIndex = 0,
            TotalWaypoints = 2,
            ScoreRoundId = 1,
            LeaseOwner = "slot_3",
            Role = "Anchor"
        };
        return (pred, rerank, safe, snap);
    }

    private static PositioningV3ActiveGrantState CommitBGrant(
        PositioningV3CtSingleAuthorityCoordinator coord,
        MockBackend backend,
        long runtimeRoundId = 1,
        int scoreRoundId = 1,
        int slot = 3,
        int grantTick = 1600)
    {
        var (pred, rerank, safe, snap) = BuildValidBInputs();
        var commitSnap = new CommitTriggerSnapshot
        {
            PlanRevisionAtGrant = 3,
            RoleRevisionAtGrant = 2,
            RoleAtGrant = "Anchor",
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            FrozenUtilitySectorRaw = "Bombsite B",
            FrozenUtilitySectorCanonical = CanonicalSector.B,
            FreezeEndTick = grantTick - 126,
            ExpectedRouteDurationMs = 12300.0,
            RoundTimeRemainingMs = 58000.0,
            AvailableRouteTimeMs = 18000.0,
            InitialNavDistance = 2890.0,
            TargetX = -1393.0f,
            TargetY = 248.6f,
            TargetZ = -168.0f,
            TotalWaypoints = 8
        };

        for (int c = 1; c <= 5; c++)
        {
            coord.TryExecuteTransactionalGrant(
                "run_fix", runtimeRoundId, scoreRoundId, grantTick - (5 - c), 1500.0 + c * 15.625,
                slot, $"p_{slot}", "CT", pred, rerank, safe, snap,
                roleCompatible: true, spotOccupied: false, spotReserved: false, routeCertified: true, spotReachable: true,
                hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
                planStable: true, roleStable: true, teamDistributionApproved: true,
                -1664.0f, -1577.7f, -263.5f, 1848.8,
                new[] { "B", "MID" }, new[] { "B", "MID" }, backend,
                commitSnapshot: commitSnap);
        }
        var active = coord.GetActiveGrant(runtimeRoundId);
        Assert.NotNull(active);
        return active!;
    }

    private static OpeningRouteCanaryGuard BuildLiveLikeGuardForB(
        PositioningV3CtSingleAuthorityCoordinator coord,
        MockBackend backend,
        int slot = 3)
    {
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, NavMeshGraph.Default);
        guard.OnNeuralDwellStarted = (s, tk, pdist, ndist, spd) =>
        {
            coord.RecordNeuralDwellStarted("run_fix", 1, tk, new RouteExecutionTelemetrySnapshot
            {
                PosX = s.LastX,
                PosY = s.LastY,
                PosZ = s.LastZ,
                PhysicalDistanceToTarget = pdist,
                RemainingNavDistance = ndist,
                SpeedAtTarget = spd,
                FinalWaypointReached = s.FinalWaypointReached,
                PhysicalToleranceReached = s.PhysicalToleranceReached
            });
        };
        guard.OnNeuralDwellReset = (s, tk, pdist, spd, reason) =>
        {
            coord.RecordNeuralDwellReset("run_fix", 1, tk, pdist, spd, reason);
        };
        guard.OnSessionTerminal = (s, evType, tk) =>
        {
            var g = coord.GetActiveGrant(1);
            if (g == null) return;
            bool isReachedCand = string.Equals(evType, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                && s.ExecutorState == CanaryExecutorState.DestinationReached
                && s.DwellCompleted;
            coord.HandleTerminalRouteEvent(
                "run_fix", 1, s.RoundId, s.RawSlot, s.IsNeuralRedirectSession, s.OriginalDestination,
                evType, isReachedCand ? "ROUTE_COMPLETED" : s.CompletionReason, tk,
                s.LastPhysicalDistanceToDestination, s.LastSpeedAtTarget, s.DwellCompleted,
                backend,
                routeSnapshot: new RouteExecutionTelemetrySnapshot
                {
                    PosX = s.LastX,
                    PosY = s.LastY,
                    PosZ = s.LastZ,
                    PhysicalDistanceToTarget = s.LastPhysicalDistanceToDestination,
                    SpeedAtTarget = s.LastSpeedAtTarget,
                    DwellStarted = s.DwellStartedTick.HasValue,
                    DwellCompleted = s.DwellCompleted,
                    DwellDurationSeconds = s.DwellDurationSeconds,
                    FinalWaypointReached = s.FinalWaypointReached,
                    PhysicalToleranceReached = s.PhysicalToleranceReached,
                    DestinationEventObserved = s.DestinationEventObserved
                });
        };

        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: slot, grantTick: 500);
        Assert.True(guard.TryStartCanaryForRound(1, slot, $"p_{slot}", "CT", "Anchor", "b_site_default_plant_box", "Bombsite B",
            -1664.0f, -1577.7f, -263.5f, -1982.0f, 344.0f, -168.0f, 400, true, false));
        Assert.True(guard.FinalizeSessionForSlot(1, slot, "NEURAL_SAFE_REDIRECT", 500));
        guard.LeaseManager.ReleaseLeaseForSlot(1, slot, 500, "NEURAL_SAFE_REDIRECT");
        Assert.True(guard.TryStartCanaryForRound(1, slot, $"p_{slot}", "CT", "Anchor", "b_short_pillar_bomb_control", "B",
            -1664.0f, -1577.7f, -263.5f, -1393.0f, 248.6f, -168.0f, 500, true, false, isNeuralRedirect: true));
        return guard;
    }

    [Fact]
    public void BombsiteBAndBAreSameCanonicalSector()
    {
        Assert.Equal(CanonicalSector.B, CanonicalSectorNormalizer.Normalize("B"));
        Assert.Equal(CanonicalSector.B, CanonicalSectorNormalizer.Normalize("Bombsite B"));
        Assert.Equal(CanonicalSector.B, CanonicalSectorNormalizer.Normalize("SITE_B"));
        Assert.Equal(CanonicalSectorNormalizer.Normalize("Bombsite B"), CanonicalSectorNormalizer.Normalize("B"));
    }

    [Fact]
    public void BombsiteAAndAAreSameCanonicalSector()
    {
        Assert.Equal(CanonicalSector.A, CanonicalSectorNormalizer.Normalize("A"));
        Assert.Equal(CanonicalSector.A, CanonicalSectorNormalizer.Normalize("Bombsite A"));
        Assert.Equal(CanonicalSector.A, CanonicalSectorNormalizer.Normalize("SITE_A"));
        Assert.Equal(CanonicalSectorNormalizer.Normalize("Bombsite A"), CanonicalSectorNormalizer.Normalize("A"));
    }

    [Fact]
    public void MidAliasesNormalizeToMid()
    {
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.Normalize("MID"));
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.Normalize("Mid"));
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.Normalize("Middle"));
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.Normalize("Conector"));
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.Normalize("Janela do Meio"));
    }

    [Fact]
    public void UnknownSectorFailsClosed()
    {
        // Nao pode inferir A/B por substring generica (ex: contendo letra A ou B)
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize("AREA_DESCONHECIDA_XYZ"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize("ALPHA_CORRIDOR"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize("BALCONY_UNKNOWN"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize(""));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize(null));

        var res = PlanPreservingSpotReranker.ResolveAllowedSector("ALPHA_CORRIDOR", null, false);
        Assert.False(res.ContextValid);
        Assert.Equal(CanonicalSector.Unknown, res.AllowedCanonicalSector);
    }

    [Fact]
    public void AmbiguousRawSectorWithoutSpotIdReturnsUnknown()
    {
        // Incorporacao #1: aliases ambiguos sem spotId resolvido retornam CanonicalSector.Unknown
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize("Catwalk / Short"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.Normalize("Meio"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.NormalizeSpotSector(null, "Catwalk / Short"));
        Assert.Equal(CanonicalSector.Unknown, CanonicalSectorNormalizer.NormalizeSpotSector("unmapped_custom_spot", "Meio"));
    }

    [Fact]
    public void CanonicalSpotIdOverridesAmbiguousRawSector()
    {
        // Incorporacao #1: spotId canonico resolvido sobrescreve alias ambiguo
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.NormalizeSpotSector("mid_catwalk_short", "Catwalk / Short"));
        Assert.Equal(CanonicalSector.B, CanonicalSectorNormalizer.NormalizeSpotSector("b_short_pillar_bomb_control", "Catwalk / Short"));
        Assert.Equal(CanonicalSector.Mid, CanonicalSectorNormalizer.NormalizeSpotSector("mid_top_mid_boxes", "Meio"));
    }

    [Fact]
    public void CanonicalSectorChangeTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 1605,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2,
            CurrentRole = "Anchor",
            CurrentUtilitySector = "MID",
            CurrentUtilitySectorRaw = "Conector",
            CurrentUtilitySectorCanonical = CanonicalSector.Mid,
            UtilitySectorObserved = true
        });
        Assert.True(dec.ShouldFallback);
        Assert.Equal("PLAN_CHANGED", dec.Reason);
        Assert.Equal(FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE, dec.Category);
    }

    [Fact]
    public void TextFormattingChangeDoesNotTriggerFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        // Comparacao entre "Bombsite B" e "B" deve ser FALSE (nao e mudanca de setor)
        var secEval = CanonicalSectorNormalizer.EvaluateSectorChange(
            CanonicalSectorNormalizer.Normalize("Bombsite B"),
            grant.FrozenUtilitySectorCanonical);
        Assert.False(secEval.SectorChanged);
        Assert.False(secEval.IsDynamicContextUnknown);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 1601,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2,
            CurrentRole = "Anchor",
            CurrentUtilitySector = "B",
            CurrentUtilitySectorRaw = "Bombsite B",
            CurrentUtilitySectorCanonical = CanonicalSectorNormalizer.Normalize("Bombsite B"),
            UtilitySectorObserved = true
        });
        Assert.False(dec.ShouldFallback);
    }

    [Fact]
    public void UtilitySpotDifferentFromNeuralSpotIsExpected()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        Assert.NotEqual(grant.FrozenUtilitySpot, grant.FrozenNeuralSpot);
        Assert.Equal("b_site_default_plant_box", grant.FrozenUtilitySpot);
        Assert.Equal("b_short_pillar_bomb_control", grant.FrozenNeuralSpot);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 1601,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2,
            CurrentRole = "Anchor",
            CurrentUtilitySector = "B",
            CurrentUtilitySectorRaw = "Bombsite B",
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            UtilitySectorObserved = true
        });
        Assert.False(dec.ShouldFallback);
    }

    [Fact]
    public void ActiveGrantUsesFrozenNeuralDestination()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        // Enquanto grant estiver COMMITTED e sem mudanca real pos-grant, destino preservado e o NeuralSpot congelado
        Assert.Equal(AuthorityHandoffState.COMMITTED, grant.TransactionState);
        var secEval = CanonicalSectorNormalizer.EvaluateSectorChange(CanonicalSector.B, grant.FrozenUtilitySectorCanonical);
        string resolvedDest = (!secEval.SectorChanged && !secEval.IsDynamicContextUnknown)
            ? grant.FrozenNeuralSpot
            : grant.FrozenUtilitySpot;
        Assert.Equal("b_short_pillar_bomb_control", resolvedDest);
    }

    [Fact]
    public void LaterUtilityOrderCannotOverwriteNeuralDestination()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        // Nova sugestao neural ou order Utility posterior dentro da mesma revisao nao pode trocar o spot congelado
        bool blocked = coord.TryBlockDestinationChange("run_fix", 1, 1, 3, "b_van_behind_apps_hold", 1620);
        Assert.True(blocked);
        Assert.Equal("b_short_pillar_bomb_control", coord.GetActiveGrant(1)!.FrozenNeuralSpot);
        Assert.Equal(1, coord.DestinationChangeBlockedCount);
    }

    [Fact]
    public void CompletedEventMustMatchActiveBotSlot()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        // Evento de slot diferente (slot 5 != 3) deve ser ignorado
        var outcome = coord.HandleTerminalRouteEvent(
            "run_fix", 1, 1, sessionSlot: 5, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 25.0, 0.0f, true, backend);

        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, outcome);
        Assert.NotNull(coord.GetActiveGrant(1));
        Assert.Contains(coord.Events, e => e.EventType == "UNCORRELATED_TERMINAL_EVENT_IGNORED");
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
    }

    [Fact]
    public void CompletedEventMustMatchRuntimeRound()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        // Round errado (runtimeRoundId 2 != 1 e scoreRoundId 2 != 1) deve ser ignorado
        var out1 = coord.HandleTerminalRouteEvent(
            "run_fix", runtimeRoundId: 2, sessionScoreRoundId: 2, sessionSlot: 3, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 20.0, 0.0f, true, backend);
        var out2 = coord.HandleTerminalRouteEvent(
            "run_fix", runtimeRoundId: 1, sessionScoreRoundId: 2, sessionSlot: 3, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            701, 20.0, 0.0f, true, backend);

        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, out1);
        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, out2);
        Assert.NotNull(coord.GetActiveGrant(1));
    }

    [Fact]
    public void CompletedUtilitySessionCannotCompleteNeuralGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        var outcome = coord.HandleTerminalRouteEvent(
            "run_fix", 1, 1, 3, isNeuralRedirectSession: false,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 20.0, 0.0f, true, backend);

        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, outcome);
        Assert.NotNull(coord.GetActiveGrant(1));
    }

    [Fact]
    public void UncorrelatedTerminalEventCannotReleaseActiveGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        // Slot errado, round errado e destino errado mesmo em evento nao-COMPLETED
        var o1 = coord.HandleTerminalRouteEvent("run_fix", 1, 1, 9, true, "b_short_pillar_bomb_control", "INTERRUPTED", "DAMAGE", 600, 500, 100f, false, backend);
        var o2 = coord.HandleTerminalRouteEvent("run_fix", 1, 1, 3, true, "outro_spot_errado", "COMPLETED", "ROUTE_COMPLETED", 605, 10, 0f, true, backend);

        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, o1);
        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, o2);
        var grant = coord.GetActiveGrant(1);
        Assert.NotNull(grant);
        Assert.False(grant!.TerminalReleased);
        Assert.Equal(2, grant.IgnoredUncorrelatedTerminalEvents);
    }

    [Fact]
    public void CompletedNeuralSessionStartsDwell()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        var outcome = coord.HandleTerminalRouteEvent(
            "run_fix", 1, 1, 3, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 40.0, 0.0f, dwellCompleted: false, backend: backend);

        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        Assert.Contains(coord.Events, e => e.EventType == "ROUTE_PATH_COMPLETED");
        Assert.Contains(coord.Events, e => e.EventType == "DESTINATION_DWELL_STARTED");
    }

    [Fact]
    public void LegacyCompletedMeansPathCompletedNotDestinationReached()
    {
        // Incorporacao #2: COMPLETED legado emite ROUTE_PATH_COMPLETED e NAO NEURAL_DESTINATION_REACHED sem dwell
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        var outcome = coord.HandleTerminalRouteEvent(
            "run_fix", 1, 1, 3, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 25.0, 0.0f, dwellCompleted: false, backend: backend);

        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        Assert.Contains(coord.Events, e => e.EventType == "ROUTE_PATH_COMPLETED");
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
    }

    [Fact]
    public void PathCompletedStartsDwellButDoesNotReleaseAuthority()
    {
        // Incorporacao #2 + #3: path COMPLETED inicia dwell mas mantem grant COMMITTED e nao libera lease
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: 3, grantTick: 500);

        var outcome = coord.HandleTerminalRouteEvent(
            "run_fix", 1, 1, 3, isNeuralRedirectSession: true,
            "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED",
            700, 30.0, 10.0f, dwellCompleted: false, backend: backend);

        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        var active = coord.GetActiveGrant(1);
        Assert.NotNull(active);
        Assert.Equal(AuthorityHandoffState.COMMITTED, active!.TransactionState);
        Assert.False(active.TerminalReleased);
        Assert.True(active.DwellStarted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "AUTHORITY_RELEASED");
    }

    [Fact]
    public void DestinationDwellRequiresTwoPointFiveSeconds()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;

        // Tick 700 inicia dwell; Tick 859 (159 ticks = 2.484s < 2.5s) NAO conclui
        guard.EvaluateTick(1, 3, 700, -1393.0f, 248.6f, -168.0f, 10f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        var mid = guard.EvaluateTick(1, 3, 859, -1393.0f, 248.6f, -168.0f, 10f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        Assert.True(mid.CanaryControlling);
        Assert.False(sess.DwellCompleted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");

        // Tick 860 (160 ticks = 2.500s) conclui dwell e emite NEURAL_DESTINATION_REACHED
        var end = guard.EvaluateTick(1, 3, 860, -1393.0f, 248.6f, -168.0f, 5f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        Assert.False(end.CanaryControlling);
        Assert.True(sess.DwellCompleted);
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED" && e.DwellDurationSeconds >= 2.5);
    }

    [Fact]
    public void LeavingToleranceResetsDwell()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;

        // Tick 700 dentro da tolerancia (0u) inicia dwell
        guard.EvaluateTick(1, 3, 700, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        Assert.Equal(700, sess.DwellStartedTick);

        // Tick 800 sai para 160u (> 135u): deve resetar dwell!
        guard.EvaluateTick(1, 3, 800, -1393.0f + 160f, 248.6f, -168.0f, 20f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        Assert.Null(sess.DwellStartedTick);
        Assert.Contains(coord.Events, e => e.EventType == "DESTINATION_DWELL_RESET");

        // Retorna no Tick 820: comeca contagem do zero; no Tick 860 (apenas 0.625s desde retorno) NAO pode concluir!
        guard.EvaluateTick(1, 3, 820, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        var early = guard.EvaluateTick(1, 3, 860, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        Assert.True(early.CanaryControlling);
        Assert.False(sess.DwellCompleted);
    }

    [Fact]
    public void DwellSpeedLimitIsPreRegistered()
    {
        // Incorporacao #4: limite de velocidade 150.0 u/s e constante pre-registrada imutavel
        Assert.Equal(150.0f, PositioningV3CtSingleAuthorityCoordinator.PreRegisteredMaxDwellSpeedUnitsPerSec);
        Assert.Equal(150.0f, OpeningRouteCanaryGuard.MaxNeuralDwellSpeedUnitsPerSec);
    }

    [Fact]
    public void PassingThroughTargetAboveSpeedDoesNotReachDestination()
    {
        // Incorporacao #4: passar correndo pelo target (> 150 u/s) nao conta como dwell nem emite NEURAL_DESTINATION_REACHED
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;

        guard.EvaluateTick(1, 3, 700, -1393.0f, 248.6f, -168.0f, 220f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        var dec = guard.EvaluateTick(1, 3, 880, -1393.0f, 248.6f, -168.0f, 220f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");

        Assert.Null(sess.DwellStartedTick);
        Assert.False(sess.DwellCompleted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
    }

    [Fact]
    public void DestinationReachedRequiresPhysicalTolerance()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        sess.WaypointIndex = Math.Max(0, sess.Route.OrderedWaypoints.Count - 1);

        // Mesmo no ultimo waypoint index, distancia fisica 180u > 135u NAO inicia dwell nem conclui
        guard.EvaluateTick(1, 3, 700, -1393.0f + 180f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        guard.EvaluateTick(1, 3, 880, -1393.0f + 180f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");

        Assert.False(sess.DwellCompleted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
    }

    [Fact]
    public void DestinationReachedEmitsOnlyOnce()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;

        guard.EvaluateTick(1, 3, 700, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        guard.EvaluateTick(1, 3, 860, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        // Segunda tentativa de terminalizacao
        var duplicate = coord.HandleTerminalRouteEvent("run_fix", 1, 1, 3, true, "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED", 861, 0.0, 0.0f, true, backend);

        Assert.Equal(TerminalRouteCandidateOutcome.IgnoredUncorrelated, duplicate);
        Assert.Equal(1, coord.Events.Count(e => e.EventType == "NEURAL_DESTINATION_REACHED"));
        Assert.Equal(1, coord.Events.Count(e => e.EventType == "AUTHORITY_RELEASED"));
    }

    [Fact]
    public void PreGrantPlanStateCannotTriggerFalseFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = grant.GrantedTick + 1,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = grant.CommitSnapshot.RoleAtGrant,
            CurrentUtilitySector = "B",
            CurrentUtilitySectorRaw = "Bombsite B",
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            UtilitySectorObserved = true,
            LastDamageTick = grant.GrantedTick - 10, // Dano anterior ao grant
            HasContact = false
        });
        Assert.False(dec.ShouldFallback);
    }

    [Fact]
    public void RealPostGrantPlanRevisionTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = grant.GrantedTick + 5,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant + 1,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = grant.CommitSnapshot.RoleAtGrant,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            UtilitySectorObserved = true
        });
        Assert.True(dec.ShouldFallback);
        Assert.Equal("PLAN_CHANGED", dec.Reason);
    }

    [Fact]
    public void RealRoleRevisionTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var dec = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = grant.GrantedTick + 5,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant + 1,
            CurrentRole = "Rotator",
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            UtilitySectorObserved = true
        });
        Assert.True(dec.ShouldFallback);
        Assert.Equal("ROLE_CHANGED", dec.Reason);
    }

    [Fact]
    public void HandoffTransactionRemainsCommittedDuringRoute()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        Assert.Equal(AuthorityHandoffState.COMMITTED, grant.TransactionState);
        Assert.False(grant.TerminalReleased);
        // Durante ROUTE_PATH_COMPLETED sem dwell completo, transacao continua COMMITTED
        coord.HandleTerminalRouteEvent("run_fix", 1, 1, 3, true, "b_short_pillar_bomb_control", "COMPLETED", "ROUTE_COMPLETED", 1750, 20.0, 0f, false, backend);
        Assert.Equal(AuthorityHandoffState.COMMITTED, grant.TransactionState);
        Assert.False(grant.TerminalReleased);
    }

    [Fact]
    public void FallbackStillRestoresUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend);

        bool ok = coord.ExecuteImmediateFallback("run_fix", 1, 1650, "CONTACT", backend, isDestinationReached: false);
        Assert.True(ok);
        Assert.Contains("RESUME_UTILITY", backend.CallLog);
        Assert.Contains(coord.Events, e => e.EventType == "UTILITY_ROUTE_RESUMED");
    }

    [Fact]
    public void ZeroLeaseOverlap()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        CommitBGrant(coord, backend);

        Assert.Equal(0, coord.OverlappingMovementOwnersCount);
        Assert.Equal(1, backend.MaxOverlap);
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;

        guard.EvaluateTick(1, 3, 700, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");
        guard.EvaluateTick(1, 3, 860, -1393.0f, 248.6f, -168.0f, 0f, "weapon_m4a1", true, true, false, "b_short_pillar_bomb_control", sess.OriginalSector, "Anchor", false, false, false, false, "None");

        Assert.Null(coord.GetActiveGrant(1));
        Assert.Empty(guard.LeaseManager.ActiveLeases);
        Assert.Equal(0, guard.LeaseManager.ComputeAccountingSummary().AuthorityResidue);
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(dir.FullName, "training_runs")))
            {
                repoRoot = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(repoRoot);

        // 1) Verifica ct_single_authority_v1 (2B.10.17)
        string ev17 = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_authority_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(ev17));
        var postSeal = new Dictionary<string, (long Size, string Sha)>
        {
            ["macrophase_state.json"] = (1271L, "16caba39398d2872da70c54f8c0b119fd9d0f10caab052f8d119f527f6fa4354"),
            ["pipeline_decisions.jsonl"] = (6317L, "cb4bec78266eba05589089c65900d161ae6cbd310c7785407c8ef40c1ca82644")
        };
        using (var d17 = JsonDocument.Parse(File.ReadAllText(ev17)))
        {
            int c17 = 0;
            foreach (var item in d17.RootElement.GetProperty("artifacts").EnumerateObject())
            {
                string relPath = item.Value.GetProperty("path").GetString()!;
                long expSize = postSeal.TryGetValue(item.Name, out var ov) ? ov.Size : item.Value.GetProperty("size_bytes").GetInt64();
                string expSha = postSeal.TryGetValue(item.Name, out var ov2) ? ov2.Sha : item.Value.GetProperty("sha256").GetString()!;
                string abs = Path.Combine(repoRoot!, relPath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(abs), $"Missing 2B.10.17 artifact: {abs}");
                var b = File.ReadAllBytes(abs);
                Assert.Equal(expSize, b.LongLength);
                Assert.Equal(expSha, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
                c17++;
            }
            Assert.Equal(19, c17);
        }

        // 2) Verifica ct_single_route_execution_diagnostic_v1 (2B.10.17.1)
        string ev171 = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_route_execution_diagnostic_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(ev171));
        using (var d171 = JsonDocument.Parse(File.ReadAllText(ev171)))
        {
            int c171 = 0;
            foreach (var item in d171.RootElement.GetProperty("artifacts").EnumerateObject())
            {
                string relPath = item.Value.GetProperty("path").GetString()!;
                long expSize = item.Value.GetProperty("size_bytes").GetInt64();
                string expSha = item.Value.GetProperty("sha256").GetString()!;
                string abs = Path.Combine(repoRoot!, relPath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(abs), $"Missing 2B.10.17.1 artifact: {abs}");
                var b = File.ReadAllBytes(abs);
                Assert.Equal(expSize, b.LongLength);
                Assert.Equal(expSha, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
                c171++;
            }
            Assert.Equal(12, c171);
        }
    }
}
