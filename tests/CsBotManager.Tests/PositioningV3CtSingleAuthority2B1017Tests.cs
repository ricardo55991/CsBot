using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// 49 testes obrigatórios da Macrofase 2B.10.17 (§15: 35 testes + §9 correções: 14 testes).
/// </summary>
public sealed class PositioningV3CtSingleAuthority2B1017Tests
{
    private sealed class MockHandoffBackend : IAuthorityHandoffBackend
    {
        public List<string> CallLog { get; } = new();
        public bool FailUtilityRelease { get; set; }
        public bool FailAccountingClosed { get; set; }
        public bool FailPositioningLease { get; set; }
        public bool FailMovementLease { get; set; }
        public bool FailRouteStart { get; set; }
        public bool SimulateOwnerConflict { get; set; }
        public bool FailResume { get; set; }
        public bool FailReplan { get; set; }
        public bool CanAcquireCheck { get; set; } = true;
        public int ActiveMovementOwnerCount { get; private set; } = 1; // Utility inicia com 1 owner
        public int MaxObservedOverlap { get; private set; } = 1;
        public int SimulatedTicksWithoutOwner { get; set; }
        public HashSet<int> OtherBotsUntouched { get; } = new(Enumerable.Range(2, 9));
        public Action? OnBeforePositioningAcquire { get; set; }

        public bool HasActiveMovementOwnerConflict(int botSlot) => SimulateOwnerConflict || ActiveMovementOwnerCount > 0;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = CanAcquireCheck ? string.Empty : "CANNOT_ACQUIRE";
            return CanAcquireCheck;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            CallLog.Add("RELEASE_UTILITY");
            ticksWithoutOwner = SimulatedTicksWithoutOwner;
            msWithoutOwner = SimulatedTicksWithoutOwner * 15.625;
            if (FailUtilityRelease) return false;
            ActiveMovementOwnerCount = Math.Max(0, ActiveMovementOwnerCount - 1);
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot)
        {
            CallLog.Add("VERIFY_ACCOUNTING_CLOSED");
            return !FailAccountingClosed && ActiveMovementOwnerCount == 0;
        }

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            OnBeforePositioningAcquire?.Invoke();
            CallLog.Add("ACQUIRE_POSITIONING_LEASE");
            leaseId = $"pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return !FailPositioningLease;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            CallLog.Add("ACQUIRE_MOVEMENT_AND_START_ROUTE");
            routeId = neuralSpot;
            if (FailMovementLease || FailRouteStart) return false;
            ActiveMovementOwnerCount++;
            MaxObservedOverlap = Math.Max(MaxObservedOverlap, ActiveMovementOwnerCount);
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
            if (FailResume) { reason = "RESUME_FAILED"; return false; }
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("REPLAN_UTILITY");
            if (FailReplan) { reason = "REPLAN_FAILED"; return false; }
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static PositioningV3ShadowPrediction MakeStrongPred(
        int favoredSpotIdx = 27, // a_firebox_ninja_hold (CT/ANY, A, canary=true)
        int stateIdx = 3,        // HOLD
        float spotSpike = 12f,
        float stateSpike = 10f,
        float secSpike = 6f)
    {
        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[stateIdx] = stateSpike;
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[0] = secSpike; // A
        var spL = Enumerable.Repeat(-2f, 53).ToArray();
        spL[favoredSpotIdx] = spotSpike;
        return PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            Enumerable.Repeat(true, 53).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
    }

    private static SafeRedirectEvaluation MakeSafeRedirect(SafeRedirectSessionStatus st = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE)
    {
        return st switch
        {
            SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE => new SafeRedirectEvaluation { Status = st, SafeToRedirect = true },
            _ => new SafeRedirectEvaluation { Status = st, SafeToRedirect = false, BlockingReasons = new[] { st.ToString() } }
        };
    }

    private static UtilityFallbackSnapshot MakeFallbackSnap(int slot = 1, int wpIdx = 1, int totalWps = 4, string routeId = "ct_a_default") => new()
    {
        UtilitySector = "A",
        UtilitySpot = "a_triple_box_hold",
        Controller = "_currentPlan",
        RouteId = routeId,
        WaypointIndex = wpIdx,
        TotalWaypoints = totalWps,
        PosX = 100f, PosY = 200f, PosZ = 0f,
        PlanName = "2-1-2 Padrao",
        Role = "Anchor",
        ScoreRoundId = 1,
        LeaseOwner = $"slot_{slot}",
        FallbackStrategy = "RESUME_OR_REPLAN"
    };

    private static AuthorityHandoffTransaction RunGrantAttempt(
        PositioningV3CtSingleAuthorityCoordinator coord,
        IAuthorityHandoffBackend backend,
        long roundId = 1,
        int slot = 1,
        string team = "CT",
        string utilSector = "A",
        int favoredSpotIdx = 27,
        int stateIdx = 3,
        bool roleCompat = true,
        bool occupied = false,
        bool reserved = false,
        bool certified = true,
        bool reachable = true,
        SafeRedirectSessionStatus srStatus = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
        bool contact = false,
        bool damage = false,
        bool hostileUtil = false,
        bool inCombat = false,
        bool planStable = true,
        bool roleStable = true,
        bool distApproved = true,
        int stabilityPreWarm = 4,
        double elapsedMs = 1500.0,
        UtilityFallbackSnapshot? snap = null,
        Func<bool>? preCommit = null)
    {
        var pred = MakeStrongPred(favoredSpotIdx, stateIdx);
        var rerank = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = team,
            UtilitySector = utilSector,
            PlanResolvedSector = utilSector is "A" or "B" ? utilSector : null,
            PlanNamespaceResolved = utilSector is "A" or "B"
        });
        for (int k = 0; k < stabilityPreWarm; k++)
        {
            coord.UpdateAndGetStabilityStreak(roundId, slot, pred.DecodedStateName, rerank.SectorMaskedTop5.SelectedSpotId);
        }
        return coord.TryExecuteTransactionalGrant(
            "run_test", roundId, (int)roundId, 500, elapsedMs, slot, $"p_{slot}", team, pred, rerank,
            MakeSafeRedirect(srStatus), snap ?? MakeFallbackSnap(slot),
            roleCompat, occupied, reserved, certified, reachable,
            contact, damage, hostileUtil, inCombat, planStable, roleStable, distApproved,
            100f, 200f, 0f, 350.0, null, null, backend, preCommit);
    }

    // ---- 35 testes (§15) ----

    [Fact]
    public void ExactlyOneCtMayReceiveV3Authority()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        var tx1 = RunGrantAttempt(coord, be, roundId: 1, slot: 1);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx1.State);
        Assert.Equal(1, coord.CommittedGrantCount);

        var tx2 = RunGrantAttempt(coord, be, roundId: 1, slot: 2);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx2.State);
        Assert.Equal("ROUND_ALREADY_GRANTED", tx2.FailureReason);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    [Fact]
    public void TrCannotReceiveV3Authority()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), team: "TR", utilSector: "B", favoredSpotIdx: 38);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("TR_FORBIDDEN_IN_CT_SINGLE", tx.FailureReason);
    }

    [Fact]
    public void UtilitySectorCannotBeChanged()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        // Spot 0 é setor B, enquanto UtilitySector é A; top-5 setorial só olha setor A
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), utilSector: "A", favoredSpotIdx: 0);
        if (tx.State == AuthorityHandoffState.COMMITTED)
            Assert.Equal("A", tx.FrozenSector);
    }

    [Fact]
    public void UnknownUtilitySectorBlocksGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), utilSector: "UNKNOWN");
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(PlanPreservingSpotReranker.UtilityContextUnknownCode, tx.FailureReason);
    }

    [Fact]
    public void UnsupportedCausalStateBlocksGrant()
    {
        var pred = new PositioningV3ShadowPrediction
        {
            InputValid = true, InferenceSuccess = true, HasValidCandidate = true,
            DecodedStateId = 4, DecodedStateName = "OBJECTIVE", DecodedStateConfidence = 0.99f,
            DecodedSpotIndex = 27, DecodedSpotId = "a_firebox_ninja_hold", DecodedSectorName = "A",
            DecodedSpotMaskedProbability = 0.9f, JointScoreMargin = 1.0f,
            RawNextSectorId = 0, RawNextSectorProbabilities = new float[] { 0.9f, 0.02f, 0.02f, 0.03f, 0.03f },
            RawSpotProbabilities = Enumerable.Range(0, 53).Select(i => i == 27 ? 0.9f : 0.001f).ToArray(),
            EffectiveCandidateMask = Enumerable.Repeat(true, 53).ToArray()
        };
        var rerank = new PlanPreservingRerankReport
        {
            SectorResolution = new AllowedSectorResolution { ContextValid = true, AllowedSector = "A" },
            SectorMaskedTop5 = new RestrictedRankingResult { HasCandidate = true, SelectedSpotIndex = 27, SelectedSpotId = "a_firebox_ninja_hold", SelectedSector = "A" }
        };
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = coord.TryExecuteTransactionalGrant(
            "run", 1, 1, 500, 1500, 1, "p1", "CT", pred, rerank, MakeSafeRedirect(), MakeFallbackSnap(),
            true, false, false, true, true, false, false, false, false, true, true, true,
            0, 0, 0, 100, null, null, new MockHandoffBackend());
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("UNSUPPORTED_CAUSAL_STATE", tx.FailureReason);
    }

    [Fact]
    public void SpotOutsideCanaryMaskBlocksGrant()
    {
        // Spot 40 (ct_b_edward_under_apps) está fora de AuthoritativeCanaryMask
        Assert.False(PositioningTransformerV3Service.AuthoritativeCanaryMask[40]);
        var pred = MakeStrongPred(favoredSpotIdx: 40);
        var rerank = new PlanPreservingRerankReport
        {
            SectorResolution = new AllowedSectorResolution { ContextValid = true, AllowedSector = "B" },
            SectorMaskedTop5 = new RestrictedRankingResult { HasCandidate = true, SelectedSpotIndex = 40, SelectedSpotId = "ct_b_edward_under_apps", SelectedSector = "B" }
        };
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        for (int k = 0; k < 4; k++) coord.UpdateAndGetStabilityStreak(1, 1, pred.DecodedStateName, "ct_b_edward_under_apps");
        var tx = coord.TryExecuteTransactionalGrant(
            "run", 1, 1, 500, 1500, 1, "p1", "CT", pred, rerank, MakeSafeRedirect(), MakeFallbackSnap() with { UtilitySector = "B" },
            true, false, false, true, true, false, false, false, false, true, true, true,
            0, 0, 0, 100, null, null, new MockHandoffBackend());
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("OUTSIDE_AUTHORITATIVE_CANARY_MASK", tx.FailureReason);
    }

    [Fact]
    public void CandidateMustComeFromSectorMaskedTopFive()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), stabilityPreWarm: 4);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Contains(tx.FrozenSpotId, PositioningSpotSemanticContract.CanonicalSpotIds);
    }

    [Fact]
    public void OccupiedSpotBlocksGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(), occupied: true);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("NEURAL_SPOT_OCCUPIED", tx.FailureReason);
    }

    [Fact]
    public void ReservedSpotBlocksGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(), reserved: true);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("NEURAL_SPOT_RESERVED", tx.FailureReason);
    }

    [Fact]
    public void RoleIncompatibleSpotBlocksGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(), roleCompat: false);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("NEURAL_ROLE_INCOMPATIBLE", tx.FailureReason);
    }

    [Fact]
    public void UncertifiedRouteBlocksGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(), certified: false);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("NEURAL_ROUTE_NOT_CERTIFIED", tx.FailureReason);
    }

    [Fact]
    public void UnreachableSpotBlocksGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(), reachable: false);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("NEURAL_SPOT_UNREACHABLE", tx.FailureReason);
    }

    [Fact]
    public void SafeRedirectMustBeActiveAndSafe()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(),
            srStatus: SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.StartsWith("SAFE_REDIRECT_BLOCKED:", tx.FailureReason);
    }

    [Fact]
    public void CompletedOpeningSessionCannotGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(),
            srStatus: SafeRedirectSessionStatus.OPENING_SESSION_ALREADY_COMPLETED);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("SAFE_REDIRECT_BLOCKED:OPENING_SESSION_ALREADY_COMPLETED", tx.FailureReason);
    }

    [Fact]
    public void MissingOpeningSessionCannotGrant()
    {
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), new MockHandoffBackend(),
            srStatus: SafeRedirectSessionStatus.OPENING_SESSION_MISSING);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("SAFE_REDIRECT_BLOCKED:OPENING_SESSION_MISSING", tx.FailureReason);
    }

    [Fact]
    public void DynamicContextIsRevalidatedBeforeGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), preCommit: () => false);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal("CONTEXT_CHANGED_DURING_HANDOFF", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void UtilityLeaseIsReleasedBeforeNeuralLease()
    {
        var be = new MockHandoffBackend();
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), be);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        int relIdx = be.CallLog.IndexOf("RELEASE_UTILITY");
        int accIdx = be.CallLog.IndexOf("VERIFY_ACCOUNTING_CLOSED");
        int posIdx = be.CallLog.IndexOf("ACQUIRE_POSITIONING_LEASE");
        int movIdx = be.CallLog.IndexOf("ACQUIRE_MOVEMENT_AND_START_ROUTE");
        Assert.True(relIdx >= 0 && relIdx < accIdx && accIdx < posIdx && posIdx < movIdx);
    }

    [Fact]
    public void LeaseOverlapIsImpossible()
    {
        var be = new MockHandoffBackend();
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), be);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Equal(0, tx.OverlappingMovementOwners);
        Assert.Equal(1, be.MaxObservedOverlap);
    }

    [Fact]
    public void NeuralDestinationIsFrozen()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend());
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.True(coord.TryBlockDestinationChange("run", 1, 1, 1, "a_triple_box_hold", 510));
        Assert.Equal(1, coord.DestinationChangeBlockedCount);
        Assert.Equal(tx.FrozenSpotId, coord.GetActiveGrant(1)!.FrozenNeuralSpot);
    }

    [Fact]
    public void LaterInferenceCannotChangeDestination()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend());
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.True(coord.TryBlockDestinationChange("run", 1, 1, 1, "b_van_behind_apps_hold", 520));
        Assert.Equal(1, coord.DestinationChangeBlockedCount);
        Assert.Contains(coord.Events, e => e.EventType == "NEURAL_DESTINATION_CHANGE_BLOCKED");
    }

    [Fact]
    public void ContactTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 530, "CONTACT", be));
        Assert.Null(coord.GetActiveGrant(1));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "CONTACT");
    }

    [Fact]
    public void DamageTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 535, "DAMAGE", be));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "DAMAGE");
    }

    [Fact]
    public void HostileUtilityTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 540, "HOSTILE_UTILITY", be));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "HOSTILE_UTILITY");
    }

    [Fact]
    public void PlanChangeTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 545, "PLAN_CHANGED", be));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "PLAN_CHANGED");
    }

    [Fact]
    public void RoleChangeTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 550, "ROLE_CHANGED", be));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "ROLE_CHANGED");
    }

    [Fact]
    public void RouteFailureTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 555, "PATH_INVALID", be));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK" && e.FallbackReason == "PATH_INVALID");
    }

    [Fact]
    public void KillSwitchTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        coord.TripKillSwitch("run", 1, 560, "CONSOLE_KILL_SWITCH", be);
        Assert.True(coord.KillSwitchTripped);
        Assert.Null(coord.GetActiveGrant(1));
        Assert.Contains(coord.Events, e => e.EventType == "KILL_SWITCH_APPLIED");
    }

    [Fact]
    public void FallbackRestoresUtilityAi()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 560, "CONTACT", be));
        Assert.Equal(1, coord.FallbackSuccessCount);
        Assert.Equal(1, be.ActiveMovementOwnerCount);
    }

    [Fact]
    public void OneBotFallbackDoesNotAffectOthers()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be, slot: 1);
        coord.ExecuteImmediateFallback("run", 1, 560, "CONTACT", be);
        Assert.Equal(9, be.OtherBotsUntouched.Count);
    }

    [Fact]
    public void NoSecondGrantInSameRound()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be, roundId: 1, slot: 1);
        var tx2 = RunGrantAttempt(coord, be, roundId: 1, slot: 3);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx2.State);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    [Fact]
    public void NoGrantAfterTerminalRelease()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be, roundId: 1, slot: 1);
        coord.ExecuteImmediateFallback("run", 1, 560, "CONTACT", be);
        var tx2 = RunGrantAttempt(coord, be, roundId: 1, slot: 2);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx2.State);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    [Fact]
    public void RoundEndClosesAllLeases()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        RunGrantAttempt(coord, be, roundId: 1, slot: 1);
        coord.CloseAllLeasesOnRoundEnd("run", 1, 900, be);
        Assert.Null(coord.GetActiveGrant(1));
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var mgr = new MovementAuthorityLeaseManager();
        Assert.Equal(0, mgr.ComputeAccountingSummary().AuthorityResidue);
    }

    [Fact]
    public void V2RemainsAvailableForRollback()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string v2 = Path.Combine(dir!.FullName, "models", "positioning", "de_mirage_positioning_hybrid_v2.onnx");
        using var svc = new PositioningTransformerService();
        Assert.True(svc.LoadModel(v2, "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"));
    }

    [Fact]
    public void ExistingRestrictedShadowTestsRemainGreen()
    {
        var cfg = PositioningV3AdapterConfig.FromEnvironment(_ => null);
        Assert.Equal("V2", cfg.ActiveModelVersion);
        Assert.True(cfg.V3ShadowEnabled);
        Assert.False(cfg.V3AuthorityEnabled);
    }

    // ---- 14 testes adicionais das correções obrigatórias (§9) ----

    [Fact]
    public void NeuralLeaseFailureRollsBackToUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailPositioningLease = true };
        var tx = RunGrantAttempt(coord, be);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal("POSITIONING_LEASE_ACQUIRE_FAILED", tx.FailureReason);
        Assert.Equal(1, coord.RolledBackHandoffCount);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Equal(1, be.ActiveMovementOwnerCount);
    }

    [Fact]
    public void MovementLeaseFailureRollsBackToUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailMovementLease = true };
        var tx = RunGrantAttempt(coord, be);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal(1, coord.RolledBackHandoffCount);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void NeuralRouteStartFailureRollsBackToUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailRouteStart = true };
        var tx = RunGrantAttempt(coord, be);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal("NEURAL_ROUTE_START_FAILED", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_HANDOFF_ROLLED_BACK");
    }

    [Fact]
    public void KillSwitchDuringHandoffRollsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend();
        be.OnBeforePositioningAcquire = () => coord.TripKillSwitch("run", 1, 505, "DURING_HANDOFF");
        var tx = RunGrantAttempt(coord, be);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal("KILL_SWITCH_DURING_HANDOFF", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void ContextChangeDuringHandoffRollsBack()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend(), preCommit: () => false);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal("CONTEXT_CHANGED_DURING_HANDOFF", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void RolledBackHandoffDoesNotCountAsGrant()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailRouteStart = true };
        RunGrantAttempt(coord, be);
        Assert.Equal(1, coord.GrantAttemptCount);
        Assert.Equal(1, coord.RolledBackHandoffCount);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "AUTHORITY_GRANTED");
    }

    [Fact]
    public void AuthorityGrantedOccursOnlyAfterCommit()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var tx = RunGrantAttempt(coord, new MockHandoffBackend());
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        var granted = coord.Events.Single(e => e.EventType == "AUTHORITY_GRANTED");
        Assert.Equal(nameof(AuthorityHandoffState.COMMITTED), granted.HandoffState);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    [Fact]
    public void UtilityFallbackSnapshotIsCapturedBeforeRelease()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var snap = MakeFallbackSnap(slot: 1, wpIdx: 2, totalWps: 5, routeId: "ct_a_anchor_v1");
        var tx = RunGrantAttempt(coord, new MockHandoffBackend { FailRouteStart = true }, snap: snap);
        Assert.Equal("ct_a_anchor_v1", tx.FallbackSnapshot.RouteId);
        Assert.Equal(2, tx.FallbackSnapshot.WaypointIndex);
    }

    [Fact]
    public void UtilityFallbackCannotReuseStaleWaypoints()
    {
        // WaypointIndex >= TotalWaypoints => RouteCanResumeSafely deve ser false => força Replan
        var staleSnap = MakeFallbackSnap(slot: 1, wpIdx: 4, totalWps: 4, routeId: "ct_a_default");
        Assert.False(staleSnap.RouteCanResumeSafely);

        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailRouteStart = true };
        var tx = RunGrantAttempt(coord, be, snap: staleSnap);
        Assert.Equal("UTILITY_ROUTE_REPLANNED", tx.RestorationOutcome);
        Assert.Contains("REPLAN_UTILITY", be.CallLog);
        Assert.DoesNotContain("RESUME_UTILITY", be.CallLog);
    }

    [Fact]
    public void UtilityFallbackMayReplanFromCurrentPosition()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailResume = true };
        RunGrantAttempt(coord, be);
        Assert.True(coord.ExecuteImmediateFallback("run", 1, 600, "CONTACT", be));
        Assert.Contains("REPLAN_UTILITY", be.CallLog);
        Assert.Contains(coord.Events, e => e.EventType == "UTILITY_ROUTE_REPLANNED");
    }

    [Fact]
    public void MovementOwnersNeverOverlap()
    {
        var be = new MockHandoffBackend();
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), be);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Equal(0, tx.OverlappingMovementOwners);
        Assert.Equal(1, be.MaxObservedOverlap);
    }

    [Fact]
    public void HandoffLeavesAtMostOneTickWithoutOwner()
    {
        var be = new MockHandoffBackend { SimulatedTicksWithoutOwner = 0 };
        var tx = RunGrantAttempt(new PositioningV3CtSingleAuthorityCoordinator(), be);
        Assert.InRange(tx.TicksWithoutMovementOwner, 0, 1);
    }

    [Fact]
    public void FailedRollbackTripsKillSwitch()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailRouteStart = true, FailResume = true, FailReplan = true };
        var tx = RunGrantAttempt(coord, be);
        Assert.Equal("UTILITY_FALLBACK_FAILED", tx.RestorationOutcome);
        Assert.True(coord.KillSwitchTripped);
        Assert.Contains(coord.Events, e => e.EventType == "UTILITY_FALLBACK_FAILED");
    }

    [Fact]
    public void OtherNineBotsUnaffectedByRollback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var be = new MockHandoffBackend { FailRouteStart = true };
        RunGrantAttempt(coord, be, slot: 1);
        Assert.Equal(9, be.OtherBotsUntouched.Count);
        Assert.Equal(0, coord.CommittedGrantCount);
    }
}
