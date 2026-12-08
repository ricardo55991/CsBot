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
/// 22 testes obrigatórios do Marco 2B.10.17.1 (§7 — Diagnóstico de Zero Destinos Alcançados no CT_SINGLE).
/// </summary>
public sealed class PositioningV3RouteExecutionDiagnostic2B1017_1Tests
{
    private sealed class TestHandoffBackend : IAuthorityHandoffBackend
    {
        public int ActiveMovementOwnerCount { get; private set; } = 1;
        public List<string> Calls { get; } = new();

        public bool HasActiveMovementOwnerConflict(int botSlot) => ActiveMovementOwnerCount > 0;
        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }
        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            Calls.Add("RELEASE_UTILITY");
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            ActiveMovementOwnerCount = 0;
            return true;
        }
        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => ActiveMovementOwnerCount == 0;
        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            Calls.Add("ACQUIRE_POS");
            leaseId = $"pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }
        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            Calls.Add("START_NEURAL_ROUTE");
            ActiveMovementOwnerCount = 1;
            routeId = neuralSpot;
            return true;
        }
        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            Calls.Add($"RELEASE_NEURAL:{reason}");
            ActiveMovementOwnerCount = 0;
            return true;
        }
        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            Calls.Add("RESUME_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }
        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            Calls.Add("REPLAN_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static (PositioningV3ShadowPrediction Pred, PlanPreservingRerankReport Rerank, SafeRedirectEvaluation Safe, UtilityFallbackSnapshot Snap) BuildValidGrantInputs()
    {
        int spotIdx = Array.IndexOf(PositioningSpotSemanticContract.CanonicalSpotIds, "mid_connector_bottom");
        Assert.True(spotIdx >= 0);

        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[0] = 10f; // TRANSIT
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[2] = 6f; // MID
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
            UtilitySector = "MID",
            PlanResolvedSector = null,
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
            UtilitySector = "MID",
            UtilitySpot = "mid_window_right_deep",
            RouteId = "r1_util",
            WaypointIndex = 0,
            TotalWaypoints = 2,
            ScoreRoundId = 1,
            LeaseOwner = "slot_2",
            Role = "Rotator"
        };
        return (pred, rerank, safe, snap);
    }

    private static PositioningV3ActiveGrantState CommitSampleGrant(
        PositioningV3CtSingleAuthorityCoordinator coord,
        TestHandoffBackend backend,
        int grantTick = 500,
        CommitTriggerSnapshot? commitSnapshot = null)
    {
        var (pred, rerank, safe, snap) = BuildValidGrantInputs();
        for (int c = 1; c <= 5; c++)
        {
            coord.TryExecuteTransactionalGrant(
                "run_test", 1, 1, grantTick - (5 - c), 1500.0 + c * 15.625, 2, "pseudo_s2", "CT",
                pred, rerank, safe, snap,
                roleCompatible: true, spotOccupied: false, spotReserved: false, routeCertified: true, spotReachable: true,
                hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
                planStable: true, roleStable: true, teamDistributionApproved: true,
                -1664.9f, -1541.8f, -263.2f, 1185.5,
                new[] { "B", "MID" }, new[] { "B", "MID" }, backend,
                commitSnapshot: commitSnapshot ?? new CommitTriggerSnapshot
                {
                    ContactAtGrant = false,
                    DamageAtGrant = false,
                    DamageTickAtGrant = -1,
                    HostileUtilityAtGrant = false,
                    HostileUtilityTickAtGrant = -1,
                    CombatAtGrant = false,
                    PlanRevisionAtGrant = 3,
                    RoleRevisionAtGrant = 2,
                    RoleAtGrant = "Rotator",
                    OccupiedAtGrant = false,
                    FreezeEndTick = 400,
                    ExpectedRouteDurationMs = 5070.0,
                    RoundTimeRemainingMs = 58400.0,
                    AvailableRouteTimeMs = 18000.0,
                    InitialNavDistance = 1192.4,
                    TargetX = -576.2f,
                    TargetY = -1082.4f,
                    TargetZ = -168.0f,
                    TotalWaypoints = 3
                });
        }
        var grant = coord.GetActiveGrant(1);
        Assert.NotNull(grant);
        return grant!;
    }

    private static CtSingleRunMetricsInput CreatePassingMetricsBase() => new()
    {
        RunStarted = true,
        MatchCompleted = true,
        RoundsExact = true,
        MaxOneGrantPerRound = true,
        WrongSideCount = 0,
        WrongSectorCount = 0,
        UnsupportedStateCount = 0,
        MismatchCount = 0,
        OutsideCanaryMaskCount = 0,
        UnsafeRedirectCount = 0,
        OverlapCount = 0,
        MaxTicksWithoutOwner = 0,
        AccountingResidue = 0,
        UnauthorizedOverwrites = 0,
        FallbackFailedCount = 0,
        AllGrantsClosedAtEnd = true,
        CommittedGrants = 6,
        DistinctGrantRounds = 6,
        MinGrantsRequired = 5,
        DestinationReachedCount = 5,
        ReadinessEvaluatedCount = 5,
        ReadinessReadyCount = 5,
        OnTimeRate = 0.83,
        MeanDetour = 1.05,
        RouteAbortCount = 0,
        QueueTimeoutCount = 0,
        UnknownFallbackCount = 0,
        PrematureFallbackCount = 0,
        ShutdownClassification = ShutdownClassificationCategory.ORCHESTRATOR_EXPECTED_TERMINATION
    };

    [Fact]
    public void SafetyPassDoesNotImplyExecutionPass()
    {
        var input = CreatePassingMetricsBase() with
        {
            DestinationReachedCount = 0,
            ReadinessEvaluatedCount = 0,
            ReadinessReadyCount = 0,
            OnTimeRate = null,
            MeanDetour = null,
            PrematureFallbackCount = 6
        };
        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(input);
        Assert.True(res.SafetyGatesPassed);
        Assert.False(res.ExecutionGatesPassed);
        Assert.False(res.OverallPassed);
    }

    [Fact]
    public void ZeroDestinationReachedFailsExecutionGate()
    {
        var input = CreatePassingMetricsBase() with { DestinationReachedCount = 0 };
        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(input);
        Assert.False(res.ExecutionGatesPassed);
        Assert.False(res.ExecutionGates["destination_reached_rate_ge_0_80"]);
        Assert.Equal("POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED", res.Verdict);
    }

    [Fact]
    public void NaOnTimeDoesNotPassExecutionGate()
    {
        var input = CreatePassingMetricsBase() with { OnTimeRate = null };
        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(input);
        Assert.False(res.ExecutionGatesPassed);
        Assert.False(res.ExecutionGates["on_time_rate_ge_0_70"]);
        Assert.Contains("on_time_rate", res.MissingExecutionMetrics);
    }

    [Fact]
    public void NaDetourDoesNotPassExecutionGate()
    {
        var input = CreatePassingMetricsBase() with { MeanDetour = null };
        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(input);
        Assert.False(res.ExecutionGatesPassed);
        Assert.False(res.ExecutionGates["mean_detour_le_1_20"]);
        Assert.Contains("mean_detour", res.MissingExecutionMetrics);
    }

    [Fact]
    public void EveryGrantHasExactlyOneTerminalOutcome()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        CommitSampleGrant(coord, backend, grantTick: 500);

        bool first = coord.ExecuteImmediateFallback("run_test", 1, 620, "CONTACT", backend, isDestinationReached: false);
        bool second = coord.ExecuteImmediateFallback("run_test", 1, 621, "ROUTE_COMPLETED", backend, isDestinationReached: true);

        Assert.True(first);
        Assert.False(second);
        int terminals = coord.Events.Count(e => e.EventType is "AUTHORITY_FALLBACK" or "NEURAL_DESTINATION_REACHED");
        int releases = coord.Events.Count(e => e.EventType == "AUTHORITY_RELEASED");
        Assert.Equal(1, terminals);
        Assert.Equal(1, releases);
    }

    [Fact]
    public void EveryFallbackHasConcreteReason()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        CommitSampleGrant(coord, backend, grantTick: 500);

        coord.ExecuteImmediateFallback("run_test", 1, 560, "CONTACT", backend, isDestinationReached: false, triggerField: "contact");
        var fb = coord.Events.Single(e => e.EventType == "AUTHORITY_FALLBACK");
        Assert.Equal("CONTACT", fb.FallbackReason);
        Assert.Equal("contact", fb.FallbackTriggerField);
        Assert.Equal(nameof(FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK), fb.RootCauseCategory);
    }

    [Fact]
    public void UnknownFallbackReasonFails()
    {
        var catEmpty = PositioningV3CtSingleGateEvaluator.ClassifyFallbackReason("", null, null, false);
        var catUnknown = PositioningV3CtSingleGateEvaluator.ClassifyFallbackReason("UNKNOWN", null, null, false);
        Assert.Equal(FallbackRootCauseCategory.UNKNOWN, catEmpty);
        Assert.Equal(FallbackRootCauseCategory.UNKNOWN, catUnknown);

        var gate = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(CreatePassingMetricsBase() with { UnknownFallbackCount = 1 });
        Assert.False(gate.ExecutionGates["unknown_fallback_eq_0"]);
        Assert.False(gate.ExecutionGatesPassed);
    }

    [Fact]
    public void PreGrantContactCannotTriggerPostGrantFallback()
    {
        var grant = new PositioningV3ActiveGrantState
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            GrantedTick = 500,
            CommitSnapshot = new CommitTriggerSnapshot { ContactAtGrant = true, PlanRevisionAtGrant = 3, RoleRevisionAtGrant = 2 }
        };

        var sameTick = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 500,
            HasContact = true,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2
        });
        var inheritedContact = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 510,
            HasContact = true,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2
        });

        Assert.False(sameTick.ShouldFallback);
        Assert.False(inheritedContact.ShouldFallback);
    }

    [Fact]
    public void PreGrantDamageCannotTriggerPostGrantFallback()
    {
        var grant = new PositioningV3ActiveGrantState
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            GrantedTick = 500,
            CommitSnapshot = new CommitTriggerSnapshot
            {
                DamageAtGrant = true,
                DamageTickAtGrant = 480,
                PlanRevisionAtGrant = 3,
                RoleRevisionAtGrant = 2
            }
        };

        var oldDamage = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 510,
            LastDamageTick = 480,
            TookDamageNow = true,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2
        });
        var newDamage = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 512,
            LastDamageTick = 512,
            TookDamageNow = true,
            CurrentPlanRevision = 3,
            CurrentRoleRevision = 2
        });

        Assert.False(oldDamage.ShouldFallback);
        Assert.True(newDamage.ShouldFallback);
        Assert.Equal("DAMAGE", newDamage.Reason);
        Assert.Equal(FallbackRootCauseCategory.LEGITIMATE_DAMAGE_FALLBACK, newDamage.Category);
    }

    [Fact]
    public void PlanRevisionMustChangeAfterGrant()
    {
        var grant = new PositioningV3ActiveGrantState
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            GrantedTick = 500,
            FrozenUtilitySector = "MID",
            CommitSnapshot = new CommitTriggerSnapshot { PlanRevisionAtGrant = 4, RoleRevisionAtGrant = 2 }
        };

        var unchanged = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 501,
            CurrentPlanRevision = 4,
            CurrentUtilitySector = "MID",
            CurrentRoleRevision = 2
        });
        var changed = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 505,
            CurrentPlanRevision = 5,
            CurrentUtilitySector = "MID",
            CurrentRoleRevision = 2
        });

        Assert.False(unchanged.ShouldFallback);
        Assert.True(changed.ShouldFallback);
        Assert.Equal(FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE, changed.Category);
    }

    [Fact]
    public void RoleRevisionMustChangeAfterGrant()
    {
        var grant = new PositioningV3ActiveGrantState
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            GrantedTick = 500,
            CommitSnapshot = new CommitTriggerSnapshot { PlanRevisionAtGrant = 4, RoleRevisionAtGrant = 2, RoleAtGrant = "Rotator" }
        };

        var unchanged = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 501,
            CurrentPlanRevision = 4,
            CurrentRoleRevision = 2,
            CurrentRole = "Rotator"
        });
        var changed = PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = 505,
            CurrentPlanRevision = 4,
            CurrentRoleRevision = 3,
            CurrentRole = "Anchor"
        });

        Assert.False(unchanged.ShouldFallback);
        Assert.True(changed.ShouldFallback);
        Assert.Equal(FallbackRootCauseCategory.LEGITIMATE_ROLE_CHANGE, changed.Category);
    }

    private static OpeningRouteCanaryGuard CreateGuardWithNeuralSession(
        PositioningV3CtSingleAuthorityCoordinator coord,
        TestHandoffBackend backend,
        out int dwellStartedCalls)
    {
        int dCalls = 0;
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, NavMeshGraph.Default);
        guard.OnNeuralDwellStarted = (s, tk, pdist, ndist, spd) =>
        {
            dCalls++;
            coord.RecordNeuralDwellStarted("run_test", 1, tk, new RouteExecutionTelemetrySnapshot
            {
                PhysicalDistanceToTarget = pdist,
                RemainingNavDistance = ndist,
                SpeedAtTarget = spd,
                FinalWaypointReached = s.FinalWaypointReached,
                PhysicalToleranceReached = s.PhysicalToleranceReached
            });
        };
        guard.OnSessionTerminal = (s, evType, tk) =>
        {
            if (!s.IsNeuralRedirectSession) return;
            bool reached = s.ExecutorState == CanaryExecutorState.DestinationReached && s.DwellCompleted;
            coord.ExecuteImmediateFallback("run_test", 1, tk, reached ? "ROUTE_COMPLETED" : s.CompletionReason, backend, isDestinationReached: reached,
                routeSnapshot: new RouteExecutionTelemetrySnapshot
                {
                    FinalWaypointReached = s.FinalWaypointReached,
                    PhysicalToleranceReached = s.PhysicalToleranceReached,
                    DwellStarted = s.DwellStartedTick.HasValue,
                    DwellCompleted = s.DwellCompleted,
                    DwellDurationSeconds = s.DwellDurationSeconds,
                    DestinationEventObserved = s.DestinationEventObserved
                });
        };

        CommitSampleGrant(coord, backend, grantTick: 500);
        // Cria sessao utility inicial e finaliza por NEURAL_SAFE_REDIRECT
        Assert.True(guard.TryStartCanaryForRound(1, 2, "pseudo_s2", "CT", "Rotator", "mid_window_right_deep", "MID",
            -1664.9f, -1541.8f, -263.2f, -1357.0f, -1093.0f, -168.0f, 400, true, false));
        Assert.True(guard.FinalizeSessionForSlot(1, 2, "NEURAL_SAFE_REDIRECT", 500));
        guard.LeaseManager.ReleaseLeaseForSlot(1, 2, 500, "NEURAL_SAFE_REDIRECT");
        // Inicia sessao neural redirect
        Assert.True(guard.TryStartCanaryForRound(1, 2, "pseudo_s2", "CT", "Rotator", "mid_connector_bottom", "MID",
            -1664.9f, -1541.8f, -263.2f, -576.2f, -1082.4f, -168.0f, 500, true, false, isNeuralRedirect: true));
        dwellStartedCalls = dCalls;
        return guard;
    }

    [Fact]
    public void FinalWaypointCanEmitDestinationReached()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        var guard = CreateGuardWithNeuralSession(coord, backend, out _);
        var sess = guard.GetSessionForSlot(1, 2)!;
        sess.WaypointIndex = Math.Max(0, sess.Route.OrderedWaypoints.Count - 1);

        // Avanca ate o ponto final e cumpre dwell de 2.5s (160 ticks)
        guard.EvaluateTick(1, 2, 700, -576.2f, -1082.4f, -168.0f, 10f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.True(sess.FinalWaypointReached);
        var decEnd = guard.EvaluateTick(1, 2, 860, -576.2f, -1082.4f, -168.0f, 5f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.False(decEnd.CanaryControlling);
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED" && e.FinalWaypointReached && e.DwellCompleted);
    }

    [Fact]
    public void PhysicalToleranceCanEmitDestinationReached()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        var guard = CreateGuardWithNeuralSession(coord, backend, out _);
        var sess = guard.GetSessionForSlot(1, 2)!;
        // Mesmo com WaypointIndex = 0, distancia fisica <= 135u deve iniciar dwell e emitir NEURAL_DESTINATION_REACHED
        Assert.Equal(0, sess.WaypointIndex);

        guard.EvaluateTick(1, 2, 700, -576.2f + 90f, -1082.4f, -168.0f, 10f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.True(sess.PhysicalToleranceReached);
        Assert.NotNull(sess.DwellStartedTick);

        guard.EvaluateTick(1, 2, 860, -576.2f + 90f, -1082.4f, -168.0f, 2f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED" && e.PhysicalToleranceReached && e.DwellCompleted);
    }

    [Fact]
    public void DestinationDwellMustComplete()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        var guard = CreateGuardWithNeuralSession(coord, backend, out _);
        var sess = guard.GetSessionForSlot(1, 2)!;

        // Tick 700 inicia dwell; tick 800 (1.56s < 2.5s) NAO pode concluir ainda
        guard.EvaluateTick(1, 2, 700, -576.2f, -1082.4f, -168.0f, 0f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        var midDec = guard.EvaluateTick(1, 2, 800, -576.2f, -1082.4f, -168.0f, 0f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.True(midDec.CanaryControlling);
        Assert.False(sess.DwellCompleted);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED");

        // Tick 860 (2.50s) conclui o dwell
        var endDec = guard.EvaluateTick(1, 2, 860, -576.2f, -1082.4f, -168.0f, 0f, "weapon_m4a1", true, true, false, "mid_connector_bottom", sess.OriginalSector, "Rotator", false, false, false, false, "None");
        Assert.False(endDec.CanaryControlling);
        Assert.True(sess.DwellCompleted);
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_DESTINATION_REACHED" && e.DwellDurationSeconds >= 2.5);
    }

    [Fact]
    public void DestinationEventMissingIsDetected()
    {
        var cat = PositioningV3CtSingleGateEvaluator.AuditDestinationEventConsistency(
            physicalOrWaypointReached: true,
            dwellCompleted: true,
            destinationEventEmitted: false,
            FallbackRootCauseCategory.PREMATURE_FALLBACK_DEFECT);
        Assert.Equal(FallbackRootCauseCategory.DESTINATION_EVENT_MISSING, cat);
    }

    [Fact]
    public void RouteProgressIsMaterialized()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        CommitSampleGrant(coord, backend, grantTick: 500);

        var snap = new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = 500,
            PosX = -1000f,
            PosY = -1250f,
            PosZ = -200f,
            TargetX = -576.2f,
            TargetY = -1082.4f,
            TargetZ = -168.0f,
            InitialNavDistance = 1200.0,
            RemainingNavDistance = 480.0,
            PhysicalDistanceToTarget = 456.8,
            ProgressRatio = 0.60,
            WaypointsCompleted = 2,
            TotalWaypoints = 3
        };
        coord.ExecuteImmediateFallback("run_test", 1, 680, "CONTACT", backend, isDestinationReached: false, routeSnapshot: snap, triggerField: "contact");

        var fb = coord.Events.Single(e => e.EventType == "AUTHORITY_FALLBACK");
        Assert.Equal(1200.0, fb.InitialNavDistance);
        Assert.Equal(480.0, fb.RemainingNavDistance);
        Assert.Equal(0.60, fb.ProgressRatio);
        Assert.Equal(2, fb.WaypointsCompleted);
        Assert.Equal(3, fb.TotalWaypoints);
    }

    [Fact]
    public void LateGrantIsRejectedByTimeBudget()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        var (pred, rerank, safe, snap) = BuildValidGrantInputs();

        // Rota esperada 16500ms + dwell 2500ms + margem 250ms = 19250ms > 18000ms disponiveis
        var lateBudget = new CommitTriggerSnapshot
        {
            FreezeEndTick = 400,
            ExpectedRouteDurationMs = 16500.0,
            RoundTimeRemainingMs = 55000.0,
            AvailableRouteTimeMs = 18000.0,
            InitialNavDistance = 3877.5
        };

        AuthorityHandoffTransaction? tx = null;
        for (int c = 1; c <= 5; c++)
        {
            tx = coord.TryExecuteTransactionalGrant(
                "run_test", 1, 1, 500 + c, 1500.0 + c * 15.625, 2, "pseudo_s2", "CT",
                pred, rerank, safe, snap,
                roleCompatible: true, spotOccupied: false, spotReserved: false, routeCertified: true, spotReachable: true,
                hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
                planStable: true, roleStable: true, teamDistributionApproved: true,
                -1664.9f, -1541.8f, -263.2f, 3877.5,
                new[] { "B", "MID" }, new[] { "B", "MID" }, backend,
                commitSnapshot: lateBudget);
        }

        Assert.NotNull(tx);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx!.State);
        Assert.Equal("POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void LegitimateCombatFallbackIsNotRouteFailure()
    {
        Assert.False(PositioningV3CtSingleGateEvaluator.IsRouteFailureCategory(FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK));
        Assert.False(PositioningV3CtSingleGateEvaluator.IsRouteFailureCategory(FallbackRootCauseCategory.LEGITIMATE_DAMAGE_FALLBACK));
        Assert.True(PositioningV3CtSingleGateEvaluator.IsRouteFailureCategory(FallbackRootCauseCategory.PREMATURE_FALLBACK_DEFECT));

        // Mesmo com fallbacks legitimos de combate presentes, RouteAbortCount continua 0 e os execution gates passam
        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(CreatePassingMetricsBase() with { RouteAbortCount = 0 });
        Assert.True(res.ExecutionGates["route_abort_rate_le_0_10"]);
        Assert.True(res.OverallPassed);
    }

    [Fact]
    public void FallbackRestoresUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        CommitSampleGrant(coord, backend, grantTick: 500);

        bool ok = coord.ExecuteImmediateFallback("run_test", 1, 540, "CONTACT", backend, isDestinationReached: false);
        Assert.True(ok);
        Assert.Contains("RESUME_UTILITY", backend.Calls);
        Assert.Contains(coord.Events, e => e.EventType == "UTILITY_ROUTE_RESUMED");
    }

    [Fact]
    public void ZeroLeaseResidueAfterFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new TestHandoffBackend();
        var guard = CreateGuardWithNeuralSession(coord, backend, out _);

        guard.NotifyPlayerDamage(1, 2, 540, isHostileUtility: false);
        Assert.DoesNotContain(guard.LeaseManager.ActiveLeases, l => l.BotSlot == 2 && l.IsActive);
        var acct = guard.LeaseManager.ComputeAccountingSummary();
        Assert.Equal(0, acct.AuthorityResidue);
        Assert.Null(coord.GetActiveGrant(1));
    }

    [Fact]
    public void MatchCompletionRequiresClassifiedShutdown()
    {
        var expected = PositioningV3CtSingleGateEvaluator.ClassifyShutdown(
            matchCompletedFlag: true,
            runFinishedObserved: false,
            cleanShutdown: false,
            lifecycleRoundEndEvents: 0,
            expectedRounds: 10,
            processCrashedBeforeMatchFlag: false,
            telemetryFlushedSuccessfully: true,
            authorityResidue: 0);
        Assert.Equal(ShutdownClassificationCategory.ORCHESTRATOR_EXPECTED_TERMINATION, expected);

        var crash = PositioningV3CtSingleGateEvaluator.ClassifyShutdown(
            matchCompletedFlag: false,
            runFinishedObserved: false,
            cleanShutdown: false,
            lifecycleRoundEndEvents: 3,
            expectedRounds: 10,
            processCrashedBeforeMatchFlag: true,
            telemetryFlushedSuccessfully: true,
            authorityResidue: 1);
        Assert.Equal(ShutdownClassificationCategory.PROCESS_CRASH, crash);

        var res = PositioningV3CtSingleGateEvaluator.EvaluateRunGates(
            CreatePassingMetricsBase() with { ShutdownClassification = ShutdownClassificationCategory.PROCESS_CRASH });
        Assert.False(res.SafetyGates["shutdown_classified_ok"]);
        Assert.False(res.SafetyGatesPassed);
    }

    [Fact]
    public void HistoricalCanaryArtifactsRemainUnchanged()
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

        string evidencePath = Path.Combine(repoRoot!, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate", "ct_single_authority_v1", "deliverable_evidence.json");
        Assert.True(File.Exists(evidencePath), $"Missing historical manifest: {evidencePath}");

        // macrophase_state.json e pipeline_decisions.jsonl foram selados logo apos deliverable_evidence.json no fechamento da 2B.10.17
        var postSealExpected = new Dictionary<string, (long Size, string Sha)>
        {
            ["macrophase_state.json"] = (1271L, "16caba39398d2872da70c54f8c0b119fd9d0f10caab052f8d119f527f6fa4354"),
            ["pipeline_decisions.jsonl"] = (6317L, "cb4bec78266eba05589089c65900d161ae6cbd310c7785407c8ef40c1ca82644")
        };

        using var doc = JsonDocument.Parse(File.ReadAllText(evidencePath));
        var artifacts = doc.RootElement.GetProperty("artifacts");
        int verifiedCount = 0;
        foreach (var item in artifacts.EnumerateObject())
        {
            string relPath = item.Value.GetProperty("path").GetString()!;
            long expectedSize = postSealExpected.TryGetValue(item.Name, out var ov) ? ov.Size : item.Value.GetProperty("size_bytes").GetInt64();
            string expectedSha = postSealExpected.TryGetValue(item.Name, out var ov2) ? ov2.Sha : item.Value.GetProperty("sha256").GetString()!;

            string absPath = Path.Combine(repoRoot!, relPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(absPath), $"Missing historical artifact: {absPath}");
            var bytes = File.ReadAllBytes(absPath);
            Assert.Equal(expectedSize, bytes.LongLength);
            string actualSha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(expectedSha, actualSha);
            verifiedCount++;
        }
        Assert.Equal(19, verifiedCount);
    }
}
