using System;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.25-R2 (TOP5_ONLY_FIX) — Prova pré-patch e regressão do defeito
/// SELECTOR_ALTERNATIVE_OVERWRITTEN em EvaluateCanonicalEligibility.
/// </summary>
public sealed class PositioningV3Top5R2FixTests
{
    private const int TrARampWaitIndex = 36; // tr_a_ramp_staging_wait
    private const string TrARampWaitId = "tr_a_ramp_staging_wait";
    private const int TrBAppsHouseIndex = 38; // tr_b_apps_house_staging
    private const string TrBAppsHouseId = "tr_b_apps_house_staging";

    private sealed class StubBackend : IAuthorityHandoffBackend
    {
        public bool HasActiveMovementOwnerConflict(int botSlot) => false;
        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason) { reason = string.Empty; return true; }
        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId) { leaseId = "lease_1"; return true; }
        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner) { ticksWithoutOwner = 0; msWithoutOwner = 0; return true; }
        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => true;
        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId) { routeId = "r1"; return true; }
        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(int roundId, int botSlot, string pseudo, PreparedNeuralRoute preparedRoute, int tick, out BoundNeuralSessionRoute? boundRoute, out string failureReason) { boundRoute = null; failureReason = string.Empty; return false; }
        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason) => true;
        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason) { reason = string.Empty; return true; }
        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason) { reason = string.Empty; return true; }
    }

    [Fact]
    public void EvaluateCanonicalEligibility_MustNotOverwriteSelectedTop5AlternativeWithReservedRank1()
    {
        int palaceIdx = TrBAppsHouseIndex; // indice TR na AuthoritativeCanaryMask
        int rampIdx = TrARampWaitIndex;
        Assert.True(PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(palaceIdx, "a_palace_deep_room"));
        Assert.True(PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(rampIdx, TrARampWaitId));

        var coord = new PositioningV3TrSingleAuthorityCoordinator(maxBotsPerRound: 2);
        coord.ResetRun("run_r2_prepatch");

        // Slot 7 reserva Rank-1 (tr_a_ramp_staging_wait)
        Assert.True(coord.SpotReservations.Registry.TryCreate(new NeuralSpotReservation
        {
            RuntimeRoundInstanceId = 33,
            BotSlot = 7,
            SpotId = TrARampWaitId,
            Sector = "A",
            Role = "SUPPORT",
            RouteId = "route_slot7_ramp",
            ObjectiveRevision = 1,
            C4Revision = "c4_v1",
            CreatedTick = 1000,
            ExpiresAtTick = 2000,
        }, out _, out _));

        // Predicao e Rerank tem Rank-1 = tr_a_ramp_staging_wait (reservado por slot 7)
        var secProbs = new float[] { 0.85f, 0.05f, 0.05f, 0.03f, 0.02f };
        var spotProbs = new float[PositioningTransformerV3Service.SpotCount];
        spotProbs[rampIdx] = 0.65f;
        spotProbs[palaceIdx] = 0.30f;

        var pred = new PositioningV3ShadowPrediction
        {
            InputValid = true,
            InferenceSuccess = true,
            HasValidCandidate = true,
            DecodedStateId = 2,
            DecodedStateName = "STAGING",
            DecodedStateConfidence = 0.90f,
            RawNextSectorId = 0,
            RawNextSectorName = "A",
            RawNextSectorProbabilities = secProbs,
            DecodedSpotIndex = rampIdx,
            DecodedSpotId = TrARampWaitId,
            DecodedSpotMaskedProbability = 0.65f,
            DecodedSpotRawProbability = 0.65f,
            RawSpotProbabilities = spotProbs,
            JointScoreMargin = 0.45f,
        };

        var rerank = new PlanPreservingRerankReport
        {
            SectorResolution = new AllowedSectorResolution
            {
                ContextValid = true,
                AllowedSector = "A",
                AllowedCanonicalSector = CanonicalSector.A,
                PlanConstraintStatus = PlanPreservingSpotReranker.PlanNamespaceResolvedStatus,
            },
            SectorMaskedTop5 = new RestrictedRankingResult
            {
                Method = "SECTOR_MASKED_TOPK",
                K = 5,
                HasCandidate = true,
                SelectedSpotIndex = rampIdx,
                SelectedSpotId = TrARampWaitId,
                SelectedSector = "A",
                CandidatesSurviving = 2,
            },
        };

        var safeEval = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            ObjectiveContextActive = false,
            RoundFrozen = false,
            RoundEnded = false,
            OpeningWindowExpired = false,
            CoordinatedEntryActive = false,
            CriticalPortalActive = false,
            QueueHold = false,
            StepTransition = false,
            RecoveryActive = false,
            HasContact = false,
            TookDamage = false,
            HostileUtility = false,
            InCombat = false,
            PlanChangedRecently = false,
            RoleChangedRecently = false,
            BombContextChangedRecently = false,
            BombsiteCommitmentStable = true,
            TradeSpacingCritical = false,
            SafeRedirectPointPassed = false,
            SpotReachable = true,
            RouteCertified = true,
        });

        // Snapshot do slot 6 ja traz o candidato alternativo Rank-2 selecionado pelo Top-5 (a_palace_deep_room)
        var snapshot = new TrCausalPreHandoffSnapshot
        {
            RunId = "run_r2_prepatch",
            RuntimeRoundInstanceId = 33,
            ScoreRoundId = 33,
            SnapshotTick = 1050,
            Team = "TR",
            BotSlot = 6,
            PlayerPseudonym = "bot_6",
            RawRole = "Support",
            ProjectedRole = TrOffensiveRole.SUPPORT,
            RoleUnambiguous = true,
            UtilitySector = "A",
            UtilitySectorRaw = "A",
            UtilitySectorCanonical = CanonicalSector.A,
            UtilitySpot = "a_palace_deep_room",
            NeuralSpot = "a_palace_deep_room",
            NeuralSpotIndex = palaceIdx,
            NeuralSector = "A",
            NeuralSectorCanonical = CanonicalSector.A,
            RouteId = "route_slot6_palace_alt",
            RouteHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            RouteCertified = true,
            EntryCertified = true,
            RouteParity = true,
            StateConfidence = 0.90f,
            SectorConfidence = 0.85f,
            SpotConfidence = 0.65f,
            JointMargin = 0.45f,
            StabilityCount = 6,
            SafeRedirectStatus = safeEval.Status,
            SafeRedirectSafe = safeEval.SafeToRedirect,
            TeamDistributionApproved = true,
            C4CarrierSlot = 2,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = false,
            BombState = TrBombState.CARRIED_BY_TEAMMATE,
            BombPositionKnown = true,
            PlantIntent = false,
            TargetBombsite = "A",
            TargetBombsiteKnown = true,
            BombRevision = "c4_v1",
            ObjectiveAuthorityOwnerSlot = 2,
            PlanRevision = 1,
            RoleRevision = 1,
            BudgetMarginMs = 4500.0,
            BudgetMarginStatus = "VALID_FINITE",
            ExpectedRouteDurationMs = 3000.0,
            AvailableRouteTimeMs = 15000.0,
            RoundTimeRemainingMs = 80000.0,
            UnknownFields = Array.Empty<string>(),
        };

        var objSnap = new TrObjectiveContextSnapshot
        {
            RuntimeRoundInstanceId = 33,
            ScoreRoundId = 33,
            SnapshotTick = 1050,
            CandidateSlot = 6,
            C4CarrierSlot = 2,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = false,
            BombState = TrBombState.CARRIED_BY_TEAMMATE,
            BombPositionKnown = true,
            PlantIntent = false,
            TargetBombsite = "A",
            TargetBombsiteKnown = true,
            BombRevision = "c4_v1",
            ObjectiveAuthorityOwnerSlot = 2,
            UnknownFields = Array.Empty<string>(),
        };

        var eval = coord.EvaluateCanonicalEligibility(
            "TR", snapshot, pred, rerank, objSnap, safeEval,
            roleCompatible: true, spotOccupied: false, routeParity: true,
            spotReachable: true, planStable: true, roleStable: true,
            backend: new StubBackend());

        // Em TR_TWO_BOT, EvaluateCanonicalEligibility deve avaliar o candidato alternativo (a_palace_deep_room)
        // e NAO sobrescreve-lo com o Rank-1 reservado (tr_a_ramp_staging_wait).
        Assert.True(eval.Eligible, $"Esperado Eligible=True para Rank-2 livre (a_palace_deep_room), mas falhou com: {eval.PrimaryRejectionReason} [{string.Join(",", eval.AllRejectionReasons)}]");
    }

    [Fact]
    public void ClassifyPairLevelGeometry_EnforcesThreeLevelsAndNeverClaimsTacticallyValidated()
    {
        // Mesmo setor A, distancia valida (~700u): GEOMETRICALLY_COMPATIBLE_PAIR
        var (pl1, cls1) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
            "tr_a_ramp_staging_wait", "Rampa A", 320f, -1590f,
            "a_palace_deep_room", "Palácio A", 90f, -2244.6f);
        Assert.Equal("GEOMETRICALLY_COMPATIBLE_PAIR", pl1);
        Assert.Equal("GEOMETRICALLY_COMPATIBLE_PAIR", cls1);
        Assert.NotEqual("TACTICALLY_VALIDATED_PAIR", pl1);

        // Redundante (< 180u)
        var (pl2, cls2) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
            "tr_b_tapete_window_market_awp", "Apartamentos B", -1590.2f, 708.2f,
            "tr_b_tapete_window_bomb_curve", "Apartamentos B", -1551.6f, 697.6f);
        Assert.Equal("REJECTED", pl2);
        Assert.Equal("CROSS_ROUTE_CONFLICT", cls2);

        // Sites opostos A + B => TECHNICALLY_COORDINATABLE_PAIR (OBJECTIVE_INCOHERENT)
        var (pl3, cls3) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
            "tr_a_ramp_staging_wait", "Rampa A", 320f, -1590f,
            "tr_b_apps_house_staging", "Apartamentos B", -764.4f, 522.1f);
        Assert.Equal("TECHNICALLY_COORDINATABLE_PAIR", pl3);
        Assert.Equal("OBJECTIVE_INCOHERENT", cls3);

        // Spot duplicado => REJECTED
        var (pl4, cls4) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
            "tr_a_ramp_staging_wait", "Rampa A", 320f, -1590f,
            "tr_a_ramp_staging_wait", "Rampa A", 320f, -1590f);
        Assert.Equal("REJECTED", pl4);
        Assert.Equal("DUPLICATE_SPOT", cls4);
    }

    [Fact]
    public void EntryRoleRemainsBlockedInTrTwoBotUnderTop5OnlyFix()
    {
        var eval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(new TrAuthorityEligibilityInput
        {
            Team = "TR",
            MaxBotsPerRound = 2,
            InferenceSuccess = true,
            HasValidCandidate = true,
            DecodedStateName = "STAGING",
            StateConfidence = 0.90f,
            SectorConfidence = 0.85f,
            SpotConfidence = 0.65f,
            JointMargin = 0.45f,
            StabilityCount = 6,
            BotSlot = 6,
            ProjectedRole = TrOffensiveRole.ENTRY,
            RoleUnambiguous = true,
            RoleCompatible = true,
            UtilitySectorKnown = true,
            SectorContextValid = true,
            AllowedCanonicalSector = CanonicalSector.A,
            HasRestrictedCandidate = true,
            CandidateFromFilteredTopFive = true,
            SelectedSpotIndex = TrARampWaitIndex,
            SelectedSpotId = TrARampWaitId,
            SelectedSector = "A",
            InAuthoritativeCanaryMask = true,
            SpotAuthorizedForTr = true,
            SpotReachable = true,
            RouteCertified = true,
            EntryCertified = true,
            RouteParity = true,
            TeamDistributionApproved = true,
            ReservationAvailable = true,
            BudgetMarginMs = 4000.0,
            AllCausalFieldsKnown = true,
            CanAcquireNeuralMovementLease = true,
            UtilityFallbackAvailable = true,
        });
        Assert.False(eval.Eligible);
        Assert.Contains("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:ENTRY", eval.AllRejectionReasons);
    }

    [Fact]
    public void SnapshotAndTelemetryEvent_CarryAll12MandatoryR2FieldsAndAimNotInstrumented()
    {
        var snap = new TrCausalPreHandoffSnapshot
        {
            NeuralSpot = "a_palace_deep_room",
            RouteId = "route_alt_2",
            RouteHash = "bbbb",
            AttemptedRank = 2,
            SelectedRank = 2,
            Rank1RejectionReason = "RANK1_RESERVED_BY_OTHER",
            EntryCertificateHash = "cccc",
            Gates14 = new Top5FourteenGatesResult
            {
                Stability = true, Role = true, Side = true, Sector = true, Route = true, Entry = true,
                Budget = true, C4 = true, Objective = true, SafeRedirect = true, TeamDistribution = true,
                Reservation = true, Occupancy = true, CrossRouteDeadlock = true,
            },
            PairLevel = "GEOMETRICALLY_COMPATIBLE_PAIR",
            PartnerSlot = 7,
            PartnerSpot = TrARampWaitId,
            SnapshotHash = "dddd",
        };
        Assert.Equal(2, snap.AttemptedRank);
        Assert.Equal(2, snap.SelectedRank);
        Assert.Equal("RANK1_RESERVED_BY_OTHER", snap.Rank1RejectionReason);
        Assert.Equal("cccc", snap.EntryCertificateHash);
        Assert.True(snap.Gates14!.AllPassed);
        Assert.Equal("GEOMETRICALLY_COMPATIBLE_PAIR", snap.PairLevel);
        Assert.Equal(7, snap.PartnerSlot);
        Assert.Equal(TrARampWaitId, snap.PartnerSpot);
        Assert.Equal("dddd", snap.SnapshotHash);
        Assert.Equal("AIM_QUALITY_NOT_INSTRUMENTED", snap.AimQualityStatus);
    }
}
