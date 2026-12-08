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
/// 43 testes obrigatórios do Marco 2B.10.17.3 (§8: 33 testes + 10 ajustes obrigatórios incorporados).
/// </summary>
public sealed class PositioningV3LocalRecovery2B1017_3Tests
{
    private sealed class MockBackend : IAuthorityHandoffBackend
    {
        public int ActiveMovementOwnerCount { get; private set; } = 1;
        public int MaxOverlap { get; private set; } = 1;
        public int AcquirePositioningCalls { get; private set; }
        public int AcquireMovementCalls { get; private set; }
        public int ReleaseNeuralCalls { get; private set; }
        public int UtilityRestoreCalls { get; private set; }
        public List<string> CallLog { get; } = new();

        public OpeningRouteCanaryGuard? BoundGuard { get; set; }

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
            AcquirePositioningCalls++;
            CallLog.Add("ACQUIRE_POS");
            leaseId = $"pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }
        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            AcquireMovementCalls++;
            CallLog.Add("START_NEURAL_ROUTE");
            ActiveMovementOwnerCount++;
            MaxOverlap = Math.Max(MaxOverlap, ActiveMovementOwnerCount);
            routeId = neuralSpot;
            return true;
        }
        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            ReleaseNeuralCalls++;
            CallLog.Add($"RELEASE_NEURAL:{reason}");
            if (BoundGuard != null)
            {
                // Único proprietário da terminalização (Ajuste 3)
                BoundGuard.FinalizeSessionForSlot(scoreRoundId, botSlot, reason, tick, fireTerminalHook: false);
                BoundGuard.LeaseManager.ReleaseLeaseForSlot(scoreRoundId, botSlot, tick, reason);
            }
            ActiveMovementOwnerCount = 0;
            return true;
        }
        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            UtilityRestoreCalls++;
            CallLog.Add("RESUME_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }
        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            UtilityRestoreCalls++;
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
        stL[0] = 10f;
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[1] = 6f;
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
        var reach = Enumerable.Repeat(true, n).ToArray();
        var cert = Enumerable.Repeat(true, n).ToArray();
        var rerank = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanResolvedSector = "Bombsite B",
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
        int grantTick = 500)
    {
        var (pred, rerank, safe, snap) = BuildValidBInputs();
        var commitSnap = new CommitTriggerSnapshot
        {
            ContactAtGrant = false,
            DamageAtGrant = false,
            DamageTickAtGrant = -1,
            HostileUtilityAtGrant = false,
            HostileUtilityTickAtGrant = -1,
            CombatAtGrant = false,
            PlanRevisionAtGrant = 3,
            RoleRevisionAtGrant = 2,
            RoleAtGrant = "Anchor",
            OccupiedAtGrant = false,
            FreezeEndTick = grantTick - 126,
            ExpectedRouteDurationMs = 12300.0,
            RoundTimeRemainingMs = 58000.0,
            AvailableRouteTimeMs = 18000.0,
            InitialNavDistance = 2890.0,
            TargetX = -1393.0f,
            TargetY = 248.6f,
            TargetZ = -168.0f,
            TotalWaypoints = 8,
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            FrozenUtilitySectorRaw = "Bombsite B",
            FrozenUtilitySectorCanonical = CanonicalSector.B
        };

        for (int c = 1; c <= 5; c++)
        {
            coord.TryExecuteTransactionalGrant(
                "run_rec", runtimeRoundId, scoreRoundId, grantTick - (5 - c), 1500.0 + c * 15.625,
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
        int slot = 3,
        Func<LocalRecoveryPreCheckInput, LocalRecoveryPreCheckInput>? mutatePreInput = null)
    {
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, NavMeshGraph.Default);
        backend.BoundGuard = guard;

        guard.OnNeuralDwellStarted = (s, tk, pdist, ndist, spd) =>
        {
            coord.RecordNeuralDwellStarted("run_rec", 1, tk, new RouteExecutionTelemetrySnapshot
            {
                PosX = s.LastX, PosY = s.LastY, PosZ = s.LastZ,
                PhysicalDistanceToTarget = pdist, RemainingNavDistance = ndist, SpeedAtTarget = spd,
                FinalWaypointReached = s.FinalWaypointReached, PhysicalToleranceReached = s.PhysicalToleranceReached
            });
        };
        guard.OnNeuralDwellReset = (s, tk, pdist, spd, reason) =>
        {
            coord.RecordNeuralDwellReset("run_rec", 1, tk, pdist, spd, reason);
        };
        guard.OnNeuralLocalRecoveryEvaluating = (s, tk, recType, recWp, navStartToNode, navNodeToOrigWp, preBlockedMs, attemptIdx) =>
        {
            var g = coord.GetActiveGrant(1)!;
            var pre = new LocalRecoveryPreCheckInput
            {
                RuntimeRoundInstanceId = 1,
                ScoreRoundId = s.RoundId,
                BotSlot = s.RawSlot,
                RecoveryType = recType,
                RecoveryAttemptIndex = attemptIdx,
                RecoveryStartTick = tk,
                PreRecoveryBlockedDurationMs = preBlockedMs,
                OriginalNeuralSpot = g.FrozenNeuralSpot,
                OriginalRouteId = g.FrozenRouteId,
                CurrentWaypointName = "wp",
                RecoveryNavMeshNodeName = recWp?.Name ?? string.Empty,
                RecoveryNodeValid = recWp != null && navStartToNode >= 0.0 && navNodeToOrigWp >= 0.0,
                RouteCertified = true,
                DestinationReachable = true,
                CurrentUtilitySectorCanonical = CanonicalSector.B,
                FrozenUtilitySectorCanonical = g.FrozenUtilitySectorCanonical,
                DynamicContextKnown = true,
                HasContact = false,
                LastDamageTick = -1,
                LastHostileUtilityTick = -1,
                GrantTick = g.GrantedTick,
                InCombat = false,
                CurrentPlanRevision = g.CommitSnapshot.PlanRevisionAtGrant,
                PlanRevisionAtGrant = g.CommitSnapshot.PlanRevisionAtGrant,
                CurrentRoleRevision = g.CommitSnapshot.RoleRevisionAtGrant,
                RoleRevisionAtGrant = g.CommitSnapshot.RoleRevisionAtGrant,
                CurrentRole = g.CommitSnapshot.RoleAtGrant,
                RoleAtGrant = g.CommitSnapshot.RoleAtGrant,
                SpotOccupied = false,
                PortalInconsistent = false,
                QueueTimeoutCritical = false,
                RemainingRouteBudgetMs = 10000.0,
                RouteValid = true,
                RoundEnded = false,
                KillSwitchActive = false,
                DwellStarted = g.DwellStarted,
                ExpectedStartToNodeNavDistance = navStartToNode,
                ExpectedNodeToOrigWaypointNavDistance = navNodeToOrigWp
            };
            if (mutatePreInput != null) pre = mutatePreInput(pre);
            return coord.TryBeginLocalRecovery("run_rec", 1, pre, 0.35, 1600.0, backend, executeFallbackOnReject: false);
        };
        guard.OnNeuralLocalRecoveryAwaitingMainProgress = (s, tk, actDist, durMs) =>
        {
            coord.MarkRecoveryNodeReachedAwaitingMainProgress("run_rec", 1, tk, actDist, durMs);
        };
        guard.OnNeuralLocalRecoveryCompleted = (s, tk, wp, detourEval, durMs) =>
        {
            coord.TryCompleteLocalRecovery("run_rec", 1, tk, wp.Name, detourEval, durMs, 0.45, 1200.0, s.PostRecoveryBlockedDurationMs, backend, executeFallbackOnFailure: true);
        };
        guard.OnSessionTerminal = (s, evType, tk) =>
        {
            var g = coord.GetActiveGrant(1);
            if (g == null || g.TerminalReleased) return;
            bool isReachedCand = string.Equals(evType, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                && s.ExecutorState == CanaryExecutorState.DestinationReached
                && s.DwellCompleted;
            coord.HandleTerminalRouteEvent(
                "run_rec", 1, s.RoundId, s.RawSlot, s.IsNeuralRedirectSession, s.OriginalDestination,
                evType, isReachedCand ? "ROUTE_COMPLETED" : s.CompletionReason, tk,
                s.LastPhysicalDistanceToDestination, s.LastSpeedAtTarget, s.DwellCompleted,
                backend,
                routeSnapshot: new RouteExecutionTelemetrySnapshot
                {
                    PosX = s.LastX, PosY = s.LastY, PosZ = s.LastZ,
                    PhysicalDistanceToTarget = s.LastPhysicalDistanceToDestination,
                    SpeedAtTarget = s.LastSpeedAtTarget,
                    DwellStarted = s.DwellStartedTick.HasValue,
                    DwellCompleted = s.DwellCompleted,
                    DwellDurationSeconds = s.DwellDurationSeconds,
                    FinalWaypointReached = s.FinalWaypointReached,
                    PhysicalToleranceReached = s.PhysicalToleranceReached,
                    DestinationEventObserved = s.DestinationEventObserved,
                    PreRecoveryBlockedDurationMs = s.PreRecoveryBlockedDurationMs,
                    RecoveryActiveDurationMs = s.RecoveryActiveDurationMs,
                    PostRecoveryBlockedDurationMs = s.PostRecoveryBlockedDurationMs,
                    LocalRecoveryStateName = s.LocalRecoveryState.ToString(),
                    RecoveryDetourRatio = s.RecoveryDetourRatio,
                    ExpectedRecoveryNavDistance = s.ExpectedRecoveryNavDistance,
                    ActualRecoveryDistance = s.ActualRecoveryDistance
                });
        };

        CommitBGrant(coord, backend, runtimeRoundId: 1, scoreRoundId: 1, slot: slot, grantTick: 500);
        Assert.True(guard.TryStartCanaryForRound(1, slot, $"p_{slot}", "CT", "Anchor", "b_site_default_plant_box", "Bombsite B",
            -1664.0f, -1577.7f, -263.5f, -1982.0f, 344.0f, -168.0f, 400, true, false));
        Assert.True(guard.FinalizeSessionForSlot(1, slot, "NEURAL_SAFE_REDIRECT", 500, fireTerminalHook: false));
        guard.LeaseManager.ReleaseLeaseForSlot(1, slot, 500, "NEURAL_SAFE_REDIRECT");
        Assert.True(guard.TryStartCanaryForRound(1, slot, $"p_{slot}", "CT", "Anchor", "b_short_pillar_bomb_control", "B",
            -1664.0f, -1577.7f, -263.5f, -1393.0f, 248.6f, -168.0f, 500, true, false, isNeuralRedirect: true));
        return guard;
    }

    private static LocalRecoveryPreCheckInput MakeSafePreCheckInput(PositioningV3ActiveGrantState grant) => new()
    {
        RuntimeRoundInstanceId = grant.RuntimeRoundInstanceId,
        ScoreRoundId = grant.ScoreRoundId,
        BotSlot = grant.BotSlot,
        RecoveryType = PositioningV3LocalRecoveryPolicy.AllowedRecoveryType,
        RecoveryAttemptIndex = 1,
        RecoveryStartTick = 580,
        PreRecoveryBlockedDurationMs = 400,
        OriginalNeuralSpot = grant.FrozenNeuralSpot,
        OriginalRouteId = grant.FrozenRouteId,
        CurrentWaypointName = "b_short_wp2",
        RecoveryNavMeshNodeName = "b_short_wp2_navnode",
        RecoveryNodeValid = true,
        RouteCertified = true,
        DestinationReachable = true,
        CurrentUtilitySectorCanonical = CanonicalSector.B,
        FrozenUtilitySectorCanonical = CanonicalSector.B,
        DynamicContextKnown = true,
        HasContact = false,
        LastDamageTick = -1,
        LastHostileUtilityTick = -1,
        GrantTick = grant.GrantedTick,
        InCombat = false,
        CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
        PlanRevisionAtGrant = grant.CommitSnapshot.PlanRevisionAtGrant,
        CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
        RoleRevisionAtGrant = grant.CommitSnapshot.RoleRevisionAtGrant,
        CurrentRole = "Anchor",
        RoleAtGrant = "Anchor",
        SpotOccupied = false,
        PortalInconsistent = false,
        QueueTimeoutCritical = false,
        RemainingRouteBudgetMs = 8000.0,
        RouteValid = true,
        RoundEnded = false,
        KillSwitchActive = false,
        DwellStarted = false,
        ExpectedStartToNodeNavDistance = 85.0,
        ExpectedNodeToOrigWaypointNavDistance = 120.0
    };

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(dir.FullName, "training_runs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    // --- §8: 33 TESTES OBRIGATÓRIOS ---

    [Fact]
    public void NavmeshNextNodeRecoveryMayRemainUnderNeuralAuthority()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);

        Assert.True(res.Allowed);
        Assert.Equal(LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_ALLOWED, res.DecisionStatus);
        Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, grant.LocalRecoveryState);
        Assert.True(grant.LocalRecoveryActive);
        Assert.False(grant.TerminalReleased);
        Assert.Equal(0, backend.ReleaseNeuralCalls);
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_LOCAL_RECOVERY_STARTED");
    }

    [Fact]
    public void LocalRecoveryPreservesFrozenDestination()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        string frozenSpot = grant.FrozenNeuralSpot;

        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.True(res.Allowed);
        Assert.Equal(frozenSpot, grant.FrozenNeuralSpot);
        Assert.Equal("b_short_pillar_bomb_control", grant.FrozenNeuralSpot);
    }

    [Fact]
    public void LocalRecoveryPreservesPositioningLease()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        string leaseId = grant.PositioningLeaseId;

        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.Equal(leaseId, coord.GetActiveGrant(1)!.PositioningLeaseId);
        Assert.Equal(0, backend.ReleaseNeuralCalls);
    }

    [Fact]
    public void LocalRecoveryPreservesMovementLease()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);

        var leaseBefore = guard.LeaseManager.GetActiveLeaseForSlot(3);
        Assert.NotNull(leaseBefore);
        int startTick = 560;
        var sess = guard.GetSessionForSlot(1, 3)!;
        // Bloqueia na posicao inicial por ticks ate disparar micro-recovery (>350ms, <=800ms)
        CanaryTickDecision? dec = null;
        for (int t = startTick; t <= startTick + 32; t += 4)
        {
            dec = guard.EvaluateTick(1, 3, t, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }

        Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, sess.LocalRecoveryState);
        Assert.NotNull(guard.LeaseManager.GetActiveLeaseForSlot(3));
        var leaseAfter = guard.LeaseManager.GetActiveLeaseForSlot(3);
        Assert.NotNull(leaseAfter);
        Assert.Equal(leaseBefore!.AcquiredTick, leaseAfter!.AcquiredTick);
        Assert.Equal(leaseBefore.RouteId, leaseAfter.RouteId);
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
        Assert.True(dec?.CanaryControlling ?? false);
    }

    [Fact]
    public void LocalRecoveryDoesNotCreateSecondGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        int grantsBefore = coord.CommittedGrantCount;

        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.Equal(grantsBefore, coord.CommittedGrantCount);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    [Fact]
    public void LocalRecoveryDoesNotCreateSecondHandoff()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        int posAcqBefore = backend.AcquirePositioningCalls;
        int movAcqBefore = backend.AcquireMovementCalls;

        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.Equal(posAcqBefore, backend.AcquirePositioningCalls);
        Assert.Equal(movAcqBefore, backend.AcquireMovementCalls);
        Assert.Single(coord.Events, e => e.EventType == "AUTHORITY_GRANTED");
    }

    [Fact]
    public void LocalRecoveryCannotChangeSector()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var input = MakeSafePreCheckInput(grant) with { CurrentUtilitySectorCanonical = CanonicalSector.A };

        var res = coord.TryBeginLocalRecovery("run", 1, input, 0.3, 1800.0, backend);
        Assert.False(res.Allowed);
        Assert.Equal(LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE, res.DecisionStatus);
        Assert.True(grant.TerminalReleased);
        Assert.Equal(CanonicalSector.B, grant.FrozenUtilitySectorCanonical);
    }

    [Fact]
    public void LocalRecoveryCannotChangeSpot()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var input = MakeSafePreCheckInput(grant) with { OriginalNeuralSpot = "b_apps_underpass" };

        var res = coord.TryBeginLocalRecovery("run", 1, input, 0.3, 1800.0, backend);
        Assert.False(res.Allowed);
        Assert.Equal("RECOVERY_GRANT_CORRELATION_MISMATCH", res.FallbackReason);
        Assert.Equal("b_short_pillar_bomb_control", grant.FrozenNeuralSpot);
    }

    [Fact]
    public void LocalRecoveryRequiresCertifiedRoute()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { RouteCertified = false }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("NEURAL_ROUTE_NOT_CERTIFIED", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void LocalRecoveryRequiresReachableDestination()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { DestinationReachable = false }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("PATH_INVALID", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void LocalRecoveryRequiresKnownDynamicContext()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { DynamicContextKnown = false }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal(LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN, res.DecisionStatus);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void ContactBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { HasContact = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("COMBAT_CONTACT_POST_GRANT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void DamageBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { LastDamageTick = grant.GrantedTick + 10 }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("DAMAGE_POST_GRANT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void HostileUtilityBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { LastHostileUtilityTick = grant.GrantedTick + 12 }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("HOSTILE_UTILITY_POST_GRANT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void CombatBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { InCombat = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("COMBAT_POST_GRANT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void PlanChangeBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant + 1 }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("PLAN_CHANGED", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void RoleChangeBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { CurrentRole = "Rotator" }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("ROLE_CHANGED", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void OccupiedTargetBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { SpotOccupied = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("SPOT_OCCUPIED", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void PortalInconsistencyBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { PortalInconsistent = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("PORTAL_INCONSISTENT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void QueueCriticalBlocksLocalRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { QueueTimeoutCritical = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.Equal("QUEUE_TIMEOUT", res.FallbackReason);
        Assert.True(grant.TerminalReleased);
    }

    [Fact]
    public void SecondRecoveryAttemptFallsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var first = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.True(first.Allowed);

        var second = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { RecoveryAttemptIndex = 2 }, 0.4, 1500.0, backend);
        Assert.False(second.Allowed);
        Assert.Equal(LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED, second.DecisionStatus);
        Assert.Equal("NEURAL_LOCAL_RECOVERY_EXHAUSTED", second.FallbackReason);
        Assert.True(grant.TerminalReleased);
        Assert.Equal(1, backend.UtilityRestoreCalls);
    }

    [Fact]
    public void RecoveryTimeoutFallsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);

        var obs = new PostGrantTriggerObservation
        {
            Tick = grant.LocalRecoveryStartTick + 100, // 1562.5ms > 1500ms
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = "Anchor",
            FrozenSpotReachableNow = true,
            LocalRecoveryActive = true,
            LocalRecoveryState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE,
            LocalRecoveryStartTick = grant.LocalRecoveryStartTick,
            LocalRecoveryActiveDurationMs = 1562.5
        };

        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("NEURAL_RECOVERY_DURATION_EXCEEDED", dec.Reason);
    }

    [Fact]
    public void RecoveryDetourLimitFallsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);

        var badDetour = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(300.0, 85.0, 120.0); // 300/205 = 1.46 > 1.20
        var obs = new PostGrantTriggerObservation
        {
            Tick = grant.LocalRecoveryStartTick + 20,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = "Anchor",
            FrozenSpotReachableNow = true,
            LocalRecoveryActive = true,
            LocalRecoveryState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE,
            LocalRecoveryStartTick = grant.LocalRecoveryStartTick,
            LocalRecoveryActiveDurationMs = 312.5,
            LocalRecoveryDetourEvaluation = badDetour
        };

        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("NEURAL_RECOVERY_DETOUR_EXCEEDED", dec.Reason);
    }

    [Fact]
    public void CompletedRecoveryReturnsToOriginalRoute()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        // Dispara micro-recovery bloqueado no tick 560+
        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }
        Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, sess.LocalRecoveryState);
        Assert.NotNull(sess.RecoveryWaypoint);
        var recWp = sess.RecoveryWaypoint!;

        // 1) Chega exatamente ao _navnode (deve ir para AWAITING_MAIN_ROUTE_PROGRESS)
        tk += 4;
        guard.EvaluateTick(1, 3, tk, recWp.X, recWp.Y, recWp.Z, 200f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
        Assert.Equal(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS, sess.LocalRecoveryState);
        Assert.False(grant.TerminalReleased);

        // 2) Avanca na direcao do waypoint principal
        var mainWp = sess.Route.OrderedWaypoints[sess.WaypointIndex];
        float dirX = mainWp.X - recWp.X;
        float dirY = mainWp.Y - recWp.Y;
        float norm = MathF.Max(1f, MathF.Sqrt(dirX * dirX + dirY * dirY));
        float stepX = recWp.X + (dirX / norm) * 60f;
        float stepY = recWp.Y + (dirY / norm) * 60f;
        tk += 4;
        var retDec = guard.EvaluateTick(1, 3, tk, stepX, stepY, mainWp.Z, 210f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);

        Assert.Equal(LocalRecoveryState.COMPLETED, sess.LocalRecoveryState);
        Assert.Equal(LocalRecoveryState.COMPLETED, grant.LocalRecoveryState);
        Assert.True(grant.RouteResumedAfterRecovery);
        Assert.False(sess.RecoveryActive);
        Assert.Equal(mainWp.Name, retDec.CurrentWaypoint?.Name);
        Assert.False(grant.TerminalReleased);
    }

    [Fact]
    public void RecoveryCompletionDoesNotEmitDestinationReached()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        coord.MarkRecoveryNodeReachedAwaitingMainProgress("run", 1, 590, 80.0, 156.0);
        var detour = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(190.0, 85.0, 120.0);

        var comp = coord.TryCompleteLocalRecovery("run", 1, 600, "b_short_wp2", detour, 312.5, 0.45, 1300.0, 0, backend);
        Assert.True(comp.Completed);
        Assert.False(grant.DestinationReached);
        Assert.False(grant.TerminalReleased);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_LOCAL_RECOVERY_COMPLETED");
    }

    [Fact]
    public void DestinationStillRequiresFinalWaypoint()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        coord.MarkRecoveryNodeReachedAwaitingMainProgress("run", 1, 590, 80.0, 156.0);
        coord.TryCompleteLocalRecovery("run", 1, 600, "b_short_wp2",
            PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(190.0, 85.0, 120.0), 312.5, 0.45, 1300.0, 0, backend);

        // Mesmo que dwellCompleted=false / sem ROUTE_PATH_COMPLETED, não pode chegar
        var outcome = coord.HandleTerminalRouteEvent(
            "run", 1, 1, 3, true, "b_short_pillar_bomb_control",
            "COMPLETED", "ROUTE_COMPLETED", 610, 40.0, 0.0f, dwellCompleted: false, backend: backend);
        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        Assert.False(grant.DestinationReached);
    }

    [Fact]
    public void DestinationStillRequiresPhysicalTolerance()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        // Distância física 250u > 135u bloqueia chegada mesmo após recovery completo
        var outcome = coord.HandleTerminalRouteEvent(
            "run", 1, 1, 3, true, "b_short_pillar_bomb_control",
            "COMPLETED", "ROUTE_COMPLETED", 650, 250.0, 0.0f, dwellCompleted: true, backend: backend,
            routeSnapshot: new RouteExecutionTelemetrySnapshot { DwellDurationSeconds = 2.6, DwellCompleted = true });

        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        Assert.False(grant.DestinationReached);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");
    }

    [Fact]
    public void DestinationStillRequiresDwell()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        var outcome = coord.HandleTerminalRouteEvent(
            "run", 1, 1, 3, true, "b_short_pillar_bomb_control",
            "COMPLETED", "ROUTE_COMPLETED", 650, 20.0, 0.0f, dwellCompleted: false, backend: backend,
            routeSnapshot: new RouteExecutionTelemetrySnapshot { DwellDurationSeconds = 1.0, DwellCompleted = false });

        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, outcome);
        Assert.False(grant.DestinationReached);
        Assert.Contains(coord.Events, e => e.EventType == "DESTINATION_DWELL_STARTED");
        Assert.DoesNotContain(coord.Events, e => e.EventType == "DESTINATION_DWELL_COMPLETED");
    }

    [Fact]
    public void TerminalRecoveryRestoresUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);
        var res = coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant) with { PortalInconsistent = true }, 0.3, 1800.0, backend);

        Assert.False(res.Allowed);
        Assert.True(grant.TerminalReleased);
        Assert.Equal(1, backend.UtilityRestoreCalls);
        Assert.Equal(1, coord.FallbackSuccessCount);
        Assert.Contains(coord.Events, e => e.EventType == "UTILITY_ROUTE_RESUMED");
    }

    [Fact]
    public void ZeroLeaseOverlapDuringRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
        Assert.Equal(1, backend.MaxOverlap);

        coord.MarkRecoveryNodeReachedAwaitingMainProgress("run", 1, 590, 80.0, 156.0);
        coord.TryCompleteLocalRecovery("run", 1, 600, "b_short_wp2",
            PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(190.0, 85.0, 120.0), 312.5, 0.5, 1200.0, 0, backend);
        Assert.Equal(1, backend.MaxOverlap);
    }

    [Fact]
    public void ZeroAccountingResidueAfterRecoveryFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3, mutatePreInput: p => p with { HasContact = true });
        var grant = coord.GetActiveGrant(1)!;

        for (int t = 560; t <= 610; t += 4)
        {
            guard.EvaluateTick(1, 3, t, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (grant.TerminalReleased) break;
        }

        Assert.True(grant.TerminalReleased);
        Assert.Empty(guard.LeaseManager.ActiveLeases);
        Assert.Equal(0, guard.LeaseManager.ComputeAccountingSummary().AuthorityResidue);
    }

    [Fact]
    public void OtherBotsUnaffectedByRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);

        // Outro CT no slot 4 permanece sob Utility AI e nunca recebe lease/sessão neural
        Assert.Null(guard.GetSessionForSlot(1, 4));
        Assert.Null(guard.LeaseManager.GetActiveLeaseForSlot(4));

        var grant = coord.GetActiveGrant(1)!;
        coord.TryBeginLocalRecovery("run", 1, MakeSafePreCheckInput(grant), 0.3, 1800.0, backend);
        Assert.Equal(3, grant.BotSlot);
        Assert.Null(guard.GetSessionForSlot(1, 4));
        Assert.Null(guard.LeaseManager.GetActiveLeaseForSlot(4));
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string? repoRoot = FindRepoRoot();
        Assert.NotNull(repoRoot);

        // 1) ct_single_authority_v1 (2B.10.17 - 19 itens)
        string ev17 = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_authority_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(ev17));
        var postSeal17 = new Dictionary<string, (long Size, string Sha)>
        {
            ["macrophase_state.json"] = (1271L, "16caba39398d2872da70c54f8c0b119fd9d0f10caab052f8d119f527f6fa4354"),
            ["pipeline_decisions.jsonl"] = (6317L, "cb4bec78266eba05589089c65900d161ae6cbd310c7785407c8ef40c1ca82644")
        };
        using (var d17 = JsonDocument.Parse(File.ReadAllText(ev17)))
        {
            int count = 0;
            foreach (var item in d17.RootElement.GetProperty("artifacts").EnumerateObject())
            {
                string rel = item.Value.GetProperty("path").GetString()!;
                long size = postSeal17.TryGetValue(item.Name, out var ov) ? ov.Size : item.Value.GetProperty("size_bytes").GetInt64();
                string sha = postSeal17.TryGetValue(item.Name, out var ov2) ? ov2.Sha : item.Value.GetProperty("sha256").GetString()!;
                var b = File.ReadAllBytes(Path.Combine(repoRoot!, rel.Replace('/', Path.DirectorySeparatorChar)));
                Assert.Equal(size, b.LongLength);
                Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
                count++;
            }
            Assert.Equal(19, count);
        }

        // 2) ct_single_route_execution_diagnostic_v1 (2B.10.17.1 - 12 itens)
        string ev171 = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_route_execution_diagnostic_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(ev171));
        using (var d171 = JsonDocument.Parse(File.ReadAllText(ev171)))
        {
            int count = 0;
            foreach (var item in d171.RootElement.GetProperty("artifacts").EnumerateObject())
            {
                string rel = item.Value.GetProperty("path").GetString()!;
                long size = item.Value.GetProperty("size_bytes").GetInt64();
                string sha = item.Value.GetProperty("sha256").GetString()!;
                var b = File.ReadAllBytes(Path.Combine(repoRoot!, rel.Replace('/', Path.DirectorySeparatorChar)));
                Assert.Equal(size, b.LongLength);
                Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
                count++;
            }
            Assert.Equal(12, count);
        }

        // 3) ct_single_route_execution_fix_v1 (2B.10.17.2 - 13 itens)
        string ev172 = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_route_execution_fix_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(ev172));
        using (var d172 = JsonDocument.Parse(File.ReadAllText(ev172)))
        {
            int count = 0;
            foreach (var item in d172.RootElement.GetProperty("artifacts").EnumerateObject())
            {
                string rel = item.Value.GetProperty("path").GetString()!;
                long size = item.Value.GetProperty("size_bytes").GetInt64();
                string sha = item.Value.GetProperty("sha256").GetString()!;
                var b = File.ReadAllBytes(Path.Combine(repoRoot!, rel.Replace('/', Path.DirectorySeparatorChar)));
                Assert.Equal(size, b.LongLength);
                Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
                count++;
            }
            Assert.Equal(13, count);
        }
    }

    // --- 10 TESTES DOS AJUSTES OBRIGATÓRIOS ---

    [Fact]
    public void RecoveryNodeReachedIsNotRecoveryCompleted()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }
        var recWp = sess.RecoveryWaypoint!;

        // Alcança apenas o _navnode (sem avançar ainda na rota principal)
        tk += 4;
        guard.EvaluateTick(1, 3, tk, recWp.X, recWp.Y, recWp.Z, 180f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);

        Assert.False(sess.RecoveryActive);
        Assert.True(sess.RecoveryNodeReached);
        Assert.Equal(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS, sess.LocalRecoveryState);
        Assert.Equal(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS, grant.LocalRecoveryState);
        Assert.False(grant.LocalRecoveryCompleted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_LOCAL_RECOVERY_COMPLETED");
    }

    [Fact]
    public void AwaitingMainRouteProgressKeepsNeuralLeases()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }
        var recWp = sess.RecoveryWaypoint!;

        tk += 4;
        guard.EvaluateTick(1, 3, tk, recWp.X, recWp.Y, recWp.Z, 180f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);

        Assert.Equal(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS, grant.LocalRecoveryState);
        Assert.True(grant.LocalRecoveryActive);
        Assert.False(grant.TerminalReleased);
        Assert.NotNull(guard.LeaseManager.GetActiveLeaseForSlot(3));
        Assert.Equal(0, backend.ReleaseNeuralCalls);
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
    }

    [Fact]
    public void AwaitingMainRouteProgressCountsAgainstRecoveryTimeout()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }
        var recWp = sess.RecoveryWaypoint!;

        // Alcança _navnode mas estaciona nele por > 1500ms em AWAITING_MAIN_ROUTE_PROGRESS
        tk += 4;
        guard.EvaluateTick(1, 3, tk, recWp.X, recWp.Y, recWp.Z, 180f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
        Assert.Equal(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS, sess.LocalRecoveryState);

        int timeoutTick = sess.RecoveryStartTick + 97; // 97/64s = 1515.625ms > 1500ms
        var dec = guard.EvaluateTick(1, 3, timeoutTick, recWp.X, recWp.Y, recWp.Z, 0f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);

        Assert.False(dec.CanaryControlling);
        Assert.Equal("NEURAL_RECOVERY_DURATION_EXCEEDED", sess.CompletionReason);
        Assert.True(grant.TerminalReleased);
        Assert.Equal(1, backend.UtilityRestoreCalls);
    }

    [Fact]
    public void DetourRatioUsesRecoveryPathOnly()
    {
        // Mesmo em rota completa de 3000u, se o trecho do recovery (start->node + node->orig_wp) é 200u e andou 300u:
        // detourRatio deve ser 300 / 200 = 1.50 (> 1.20), e NUNCA 300 / 3000 = 0.10.
        var eval = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(
            actualRecoveryDistance: 300.0,
            navDistStartToNode: 80.0,
            navDistNodeToOrigWaypoint: 120.0);

        Assert.True(eval.IsValid);
        Assert.Equal(200.0, eval.ExpectedRecoveryNavDistance, 3);
        Assert.Equal(1.50, eval.DetourRatio, 4);
        Assert.True(eval.DetourRatio > PositioningV3LocalRecoveryPolicy.MaxLocalRecoveryNavDetourRatio);
    }

    [Fact]
    public void ZeroExpectedRecoveryDistanceIsHandled()
    {
        var zeroDenom = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(50.0, 0.0, 0.0);
        Assert.False(zeroDenom.IsValid);
        Assert.Equal("NEURAL_RECOVERY_ZERO_EXPECTED_DISTANCE", zeroDenom.FailureReason);

        var nanEval = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(double.NaN, 50.0, 50.0);
        Assert.False(nanEval.IsValid);
        Assert.Equal("NEURAL_RECOVERY_DETOUR_NON_FINITE", nanEval.FailureReason);

        var noPathEval = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(50.0, -1.0, 80.0);
        Assert.False(noPathEval.IsValid);
        Assert.Equal("NEURAL_RECOVERY_NO_NAVMESH_PATH", noPathEval.FailureReason);
    }

    [Fact]
    public void RecoveryRejectionProducesSingleTerminalEvent()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3, mutatePreInput: p => p with { HasContact = true });
        var grant = coord.GetActiveGrant(1)!;

        for (int t = 560; t <= 610; t += 4)
        {
            guard.EvaluateTick(1, 3, t, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (grant.TerminalReleased) break;
        }

        Assert.Equal(1, grant.TerminalEventEmittedCount);
        Assert.Equal(1, grant.FallbackExecutedCount);
        Assert.Equal(1, grant.LeaseReleaseInvocationCount);
        Assert.Equal(1, grant.UtilityRestorationInvocationCount);
        Assert.Equal(1, backend.ReleaseNeuralCalls);
        Assert.Equal(1, backend.UtilityRestoreCalls);
        Assert.Single(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK");
        Assert.Single(coord.Events, e => e.EventType == "AUTHORITY_RELEASED");
    }

    [Fact]
    public void LocalRecoveryFallbackIsIdempotent()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitBGrant(coord, backend);

        Assert.True(coord.ExecuteImmediateFallback("run", 1, 590, "NEURAL_LOCAL_RECOVERY_EXHAUSTED", backend));
        Assert.False(coord.ExecuteImmediateFallback("run", 1, 591, "NEURAL_LOCAL_RECOVERY_EXHAUSTED", backend));

        Assert.Equal(1, grant.TerminalEventEmittedCount);
        Assert.Equal(1, grant.FallbackExecutedCount);
        Assert.Equal(1, backend.ReleaseNeuralCalls);
        Assert.Equal(1, backend.UtilityRestoreCalls);
        Assert.Single(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK");
    }

    [Fact]
    public void SessionFinishAndAuthorityReleaseAreNotDuplicated()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var grant = coord.GetActiveGrant(1)!;

        Assert.True(coord.ExecuteImmediateFallback("run", 1, 590, "NEURAL_RECOVERY_DETOUR_EXCEEDED", backend));
        // Chamada extra de FinalizeSessionForSlot ou ReleaseLeaseForSlot nao deve emitir nem restaurar novamente
        Assert.False(guard.FinalizeSessionForSlot(1, 3, "DUPLICATE_CALL", 591, fireTerminalHook: true));
        Assert.False(guard.LeaseManager.ReleaseLeaseForSlot(1, 3, 591, "DUPLICATE_LEASE_CALL"));

        Assert.Equal(1, grant.TerminalEventEmittedCount);
        Assert.Equal(1, grant.FallbackExecutedCount);
        Assert.Equal(1, backend.ReleaseNeuralCalls);
        Assert.Equal(1, backend.UtilityRestoreCalls);
    }

    [Fact]
    public void HistoricalBlockedDurationDoesNotCancelAllowedRecovery()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        // Acumula bloqueio prévio próximo ao teto (ex: 750ms <= 800ms) -> deve autorizar recovery e NÃO reutilizar 750ms para cancelar logo após
        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }

        Assert.Equal(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE, sess.LocalRecoveryState);
        Assert.True(sess.PreRecoveryBlockedDurationMs >= 350);
        Assert.Equal(0, sess.BlockedDurationMs);

        // Próximos ticks em recovery (4 ticks * 62.5ms = 250ms < 1500ms; antes teria somado >800ms/900ms com o histórico!)
        for (int i = 1; i <= 4; i++)
        {
            tk += 4;
            var d = guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            Assert.True(d.CanaryControlling);
            Assert.False(grant.TerminalReleased);
        }
    }

    [Fact]
    public void SecondBlockAfterRecoveryFallsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var guard = BuildLiveLikeGuardForB(coord, backend, slot: 3);
        var sess = guard.GetSessionForSlot(1, 3)!;
        var grant = coord.GetActiveGrant(1)!;

        int tk = 560;
        for (; tk <= 620; tk += 4)
        {
            guard.EvaluateTick(1, 3, tk, -1664.0f, -1577.7f, -263.5f, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (sess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE) break;
        }
        var recWp = sess.RecoveryWaypoint!;

        // Completa o 1o recovery corretamente
        tk += 4;
        guard.EvaluateTick(1, 3, tk, recWp.X, recWp.Y, recWp.Z, 200f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
        var mainWp = sess.Route.OrderedWaypoints[sess.WaypointIndex];
        float dx = mainWp.X - recWp.X;
        float dy = mainWp.Y - recWp.Y;
        float norm = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
        float stepX = recWp.X + (dx / norm) * 60f;
        float stepY = recWp.Y + (dy / norm) * 60f;
        tk += 4;
        guard.EvaluateTick(1, 3, tk, stepX, stepY, mainWp.Z, 200f, "weapon_usp_silencer", true, true, false,
            "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
        Assert.Equal(LocalRecoveryState.COMPLETED, sess.LocalRecoveryState);

        // Bot volta a bloquear após COMPLETED: segunda tentativa proibida -> NEURAL_LOCAL_RECOVERY_EXHAUSTED
        for (int i = 0; i < 12; i++)
        {
            tk += 4;
            guard.EvaluateTick(1, 3, tk, stepX, stepY, mainWp.Z, 0f, "weapon_usp_silencer", true, true, false,
                "b_short_pillar_bomb_control", "B", "Anchor", false, false, false, tickIntervalMs: 62.5);
            if (grant.TerminalReleased) break;
        }

        Assert.True(grant.TerminalReleased);
        Assert.Equal("NEURAL_LOCAL_RECOVERY_EXHAUSTED", sess.CompletionReason);
        Assert.Equal(LocalRecoveryState.EXHAUSTED, grant.LocalRecoveryState);
        Assert.Equal(1, grant.FallbackExecutedCount);
        Assert.Equal(1, backend.UtilityRestoreCalls);
    }
}
