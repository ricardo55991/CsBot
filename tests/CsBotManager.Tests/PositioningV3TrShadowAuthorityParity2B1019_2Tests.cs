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
/// MACROFASE 2B.10.19.2 — FASES B + E + F:
/// 20 testes [Fact] obrigatorios provando predicado canonico unico entre Shadow TR e Autoridade,
/// limiares congelados (0.80 / 0.35 / 0.35 / 0.30 / 5), paridade nos 146 ticks de 2B.10.19.1,
/// semantica exata das confidences e replay deterministico dos 9 cenarios da FASE F.
/// </summary>
public sealed class PositioningV3TrShadowAuthorityParity2B1019_2Tests
{
    private const int TrARampWaitIndex = 36; // tr_a_ramp_staging_wait
    private const string TrARampWaitId = "tr_a_ramp_staging_wait";
    private const int TrBAppsHouseIndex = 38; // tr_b_apps_house_staging
    private const string TrBAppsHouseId = "tr_b_apps_house_staging";

    private sealed class ReadOnlyParityBackend : IAuthorityHandoffBackend
    {
        public bool HasActiveMovementOwnerConflict(int botSlot) => false;
        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }
        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            leaseId = string.Empty;
            return false;
        }
        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            return false;
        }
        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => true;
        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = string.Empty;
            return false;
        }
        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(int roundId, int botSlot, string pseudo, PreparedNeuralRoute preparedRoute, int tick, out BoundNeuralSessionRoute? boundRoute, out string failureReason)
        {
            boundRoute = null;
            failureReason = "READ_ONLY";
            return false;
        }
        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason) => true;
        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = string.Empty;
            return true;
        }
        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = string.Empty;
            return true;
        }
    }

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
        "tr_single_shadow_authority_parity_v1");

    private static string Sha256FileHex(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static PositioningV3ShadowPrediction MakePredWithConfidences(
        float stateConf,
        float sectorConf,
        float spotConf,
        float jointMargin,
        int spotIdx = TrBAppsHouseIndex,
        string spotId = TrBAppsHouseId,
        string sectorName = "B",
        int sectorId = 1,
        string stateName = "STAGING")
    {
        var secProbs = new float[] { 0.05f, 0.05f, 0.05f, 0.05f, 0.05f };
        if (sectorId >= 0 && sectorId < secProbs.Length) secProbs[sectorId] = sectorConf;
        var spotProbs = new float[PositioningTransformerV3Service.SpotCount];
        if (spotIdx >= 0 && spotIdx < spotProbs.Length) spotProbs[spotIdx] = spotConf;

        return new PositioningV3ShadowPrediction
        {
            InputValid = true,
            InferenceSuccess = true,
            HasValidCandidate = true,
            DecodedStateId = 2,
            DecodedStateName = stateName,
            DecodedStateConfidence = stateConf,
            RawNextSectorId = sectorId,
            RawNextSectorName = sectorName,
            RawNextSectorProbabilities = secProbs,
            DecodedSpotIndex = spotIdx,
            DecodedSpotId = spotId,
            DecodedSpotMaskedProbability = spotConf,
            DecodedSpotRawProbability = spotConf,
            RawSpotProbabilities = spotProbs,
            JointScoreMargin = jointMargin,
        };
    }

    private static PlanPreservingRerankReport MakeRerank(
        string spotId = TrBAppsHouseId,
        int spotIdx = TrBAppsHouseIndex,
        string sector = "B") => new()
        {
            SectorResolution = new AllowedSectorResolution
            {
                ContextValid = true,
                AllowedSector = sector,
                AllowedCanonicalSector = CanonicalSectorNormalizer.Normalize(sector),
                PlanConstraintStatus = PlanPreservingSpotReranker.PlanNamespaceResolvedStatus,
            },
            SectorMaskedTop5 = new RestrictedRankingResult
            {
                Method = "SECTOR_MASKED_TOPK",
                K = 5,
                HasCandidate = true,
                SelectedSpotIndex = spotIdx,
                SelectedSpotId = spotId,
                SelectedSector = sector,
                CandidatesSurviving = 1,
            },
        };

    private static TrObjectiveContextSnapshot MakeSafeObjective(
        long roundId = 1001,
        int botSlot = 5,
        bool isCarrier = false,
        TrBombState bombState = TrBombState.CARRIED_BY_TEAMMATE,
        bool plantIntent = false) => new()
        {
            RuntimeRoundInstanceId = roundId,
            ScoreRoundId = 1,
            SnapshotTick = 8000,
            CandidateSlot = botSlot,
            C4CarrierSlot = isCarrier ? botSlot : 9,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = isCarrier,
            BombState = bombState,
            BombPositionKnown = true,
            BombPosX = -500f,
            BombPosY = 550f,
            BombPosZ = -80f,
            PlantIntent = plantIntent,
            TargetBombsite = "B",
            TargetBombsiteKnown = true,
            BombRevision = "rev-1",
            ObjectiveAuthorityOwnerSlot = -1,
            UnknownFields = Array.Empty<string>(),
        };

    private static TrSafeRedirectEvaluation MakeSafeRedirect(bool safe = true) =>
        PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            ObjectiveContextActive = false,
            RoundFrozen = false,
            RoundEnded = false,
            OpeningWindowExpired = false,
            CoordinatedEntryActive = false,
            BombsiteCommitmentStable = true,
            SpotReachable = true,
            RouteCertified = safe,
        });

    private static TrAuthorityEligibilityInput MakeCanonicalInput(
        float stateConf = 0.90f,
        float sectorConf = 0.50f,
        float spotConf = 0.50f,
        float jointMargin = 0.45f,
        int stability = 5,
        TrOffensiveRole role = TrOffensiveRole.SUPPORT,
        bool routeCertified = true,
        bool entryCertified = true,
        bool routeParity = true,
        bool isCarrier = false,
        bool objectiveActive = false,
        double? budgetMarginMs = 1500.0,
        int spotIdx = TrBAppsHouseIndex,
        string spotId = TrBAppsHouseId,
        string sector = "B")
    {
        var obj = MakeSafeObjective(
            roundId: 1001,
            botSlot: 5,
            isCarrier: isCarrier,
            bombState: isCarrier ? TrBombState.CARRIED_BY_CANDIDATE : TrBombState.CARRIED_BY_TEAMMATE,
            plantIntent: objectiveActive);
        return new TrAuthorityEligibilityInput
        {
            Team = "TR",
            ActiveNeuralLeasesInRound = 0,
            MaxBotsPerRound = 1,
            InferenceSuccess = true,
            HasValidCandidate = true,
            DecodedStateName = "STAGING",
            StateConfidence = stateConf,
            SectorConfidence = sectorConf,
            SpotConfidence = spotConf,
            JointMargin = jointMargin,
            StabilityCount = stability,
            BotSlot = 5,
            ProjectedRole = role,
            RoleUnambiguous = role != TrOffensiveRole.UNKNOWN,
            RoleCompatible = true,
            UtilitySectorKnown = true,
            SectorContextValid = true,
            AllowedCanonicalSector = CanonicalSectorNormalizer.Normalize(sector),
            HasRestrictedCandidate = true,
            CandidateFromFilteredTopFive = true,
            SelectedSpotIndex = spotIdx,
            SelectedSpotId = spotId,
            SelectedSector = sector,
            InAuthoritativeCanaryMask = true,
            SpotAuthorizedForTr = true,
            ObjectiveContext = obj,
            IsBombPlanted = false,
            BombRevisionAtEvaluation = "rev-1",
            BombRevisionAtHandoff = "rev-1",
            TargetBombsiteCommittedMatch = true,
            SpotOccupied = false,
            SpotReachable = true,
            RouteCertified = routeCertified,
            EntryCertified = entryCertified,
            RouteParity = routeParity,
            SafeRedirect = MakeSafeRedirect(true),
            HasContact = false,
            TookDamage = false,
            InCombat = false,
            HostileUtility = false,
            PlanStable = true,
            RoleStable = true,
            TeamDistributionApproved = true,
            ReservedByOther = false,
            ReservationAvailable = true,
            BudgetMarginMs = budgetMarginMs,
            AllCausalFieldsKnown = true,
            HasActiveMovementOwnerConflict = false,
            CanAcquireNeuralMovementLease = true,
            UtilityFallbackAvailable = true,
        };
    }

    private static (TrSingleContractDecision Shadow, TrAuthorityEligibilityEvaluation Auth, string? AuthPrimary) EvaluateBothShadowAndAuthority(
        float stateConf,
        float sectorConf,
        float spotConf,
        float jointMargin,
        int stability,
        int spotIdx = TrBAppsHouseIndex,
        string spotId = TrBAppsHouseId,
        string sector = "B",
        int sectorId = 1,
        TrOffensiveRole role = TrOffensiveRole.SUPPORT,
        bool routeCert = true,
        bool entryCert = true,
        double? budgetMarginMs = 2500.0)
    {
        var pred = MakePredWithConfidences(stateConf, sectorConf, spotConf, jointMargin, spotIdx, spotId, sector, sectorId);
        var rerank = MakeRerank(spotId, spotIdx, sector);
        var obj = MakeSafeObjective(1001, 5);
        var safe = MakeSafeRedirect(routeCert);
        var roleProj = new TrRoleProjection { Role = role, Unambiguous = role != TrOffensiveRole.UNKNOWN, Source = "TEST" };

        var shadowInput = new TrSingleCandidateInput
        {
            Team = "TR",
            ActiveNeuralLeasesInRound = 0,
            DecodedStateName = "STAGING",
            SectorResolution = rerank.SectorResolution,
            RestrictedRanking = rerank.SectorMaskedTop5,
            CandidateFromFilteredTopFive = true,
            Role = roleProj,
            RoleCompatible = true,
            UtilitySectorKnown = true,
            ObjectiveContext = obj,
            BombRevisionAtEvaluation = "rev-1",
            BombRevisionAtHandoff = "rev-1",
            IsBombPlanted = false,
            SpotOccupied = false,
            RouteCertified = routeCert,
            EntrySegmentCertified = entryCert,
            SpotReachable = true,
            SpotAuthorizedForTr = PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(spotIdx, spotId),
            InAuthoritativeCanaryMask = PositioningTransformerV3Service.AuthoritativeCanaryMask[spotIdx],
            SafeRedirect = safe,
            StateConfidence = stateConf,
            SectorConfidence = sectorConf,
            SpotConfidence = spotConf,
            JointScoreMargin = jointMargin,
            StabilityCount = stability,
            BudgetMarginMs = budgetMarginMs,
            RouteParity = routeCert && entryCert,
            AllCausalFieldsKnown = true,
            TeamDistributionApproved = true,
            ReservationAvailable = true,
            UtilityFallbackAvailable = true,
        };
        var shadowDec = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(shadowInput);

        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var authSnap = new TrCausalPreHandoffSnapshot
        {
            RunId = "parity_test",
            RuntimeRoundInstanceId = 1001,
            ScoreRoundId = 1,
            SnapshotTick = 8000,
            Team = "TR",
            BotSlot = 5,
            PlayerPseudonym = "bot_5",
            RawRole = role.ToString(),
            ProjectedRole = role,
            RoleUnambiguous = role != TrOffensiveRole.UNKNOWN,
            UtilitySector = sector,
            UtilitySpot = spotId,
            NeuralSpot = spotId,
            NeuralSpotIndex = spotIdx,
            NeuralSector = sector,
            NeuralSectorCanonical = CanonicalSectorNormalizer.Normalize(sector),
            RouteId = "route_1",
            RouteHash = new string('a', 64),
            RouteCertified = routeCert,
            EntryCertified = entryCert,
            RouteParity = routeCert && entryCert,
            StateConfidence = stateConf,
            SectorConfidence = sectorConf,
            SpotConfidence = spotConf,
            JointMargin = jointMargin,
            StabilityCount = stability,
            SafeRedirectStatus = safe.Status,
            SafeRedirectSafe = safe.SafeToRedirect,
            TeamDistributionApproved = true,
            C4CarrierSlot = obj.C4CarrierSlot,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = false,
            BombState = obj.BombState,
            BombPositionKnown = true,
            PlantIntent = false,
            TargetBombsite = "B",
            TargetBombsiteKnown = true,
            BombRevision = "rev-1",
            ObjectiveAuthorityOwnerSlot = -1,
            PlanRevision = 1,
            RoleRevision = 1,
            BudgetMarginMs = budgetMarginMs,
            BudgetMarginStatus = budgetMarginMs.HasValue ? FiniteTelemetryNumber.StatusFinite : FiniteTelemetryNumber.StatusRouteNotPrepared,
        };
        var backend = new ReadOnlyParityBackend();
        var authEval = coord.EvaluateCanonicalEligibility(
            "TR", authSnap, pred, rerank, obj, safe,
            roleCompatible: true, spotOccupied: false, routeParity: routeCert && entryCert,
            spotReachable: true, planStable: true, roleStable: true, backend: backend);
        string? authPrimary = coord.ValidatePreConditionsReadOnly(
            "TR", authSnap, pred, rerank, obj, safe,
            roleCompatible: true, spotOccupied: false, routeParity: routeCert && entryCert,
            spotReachable: true, planStable: true, roleStable: true, backend: backend);

        return (shadowDec, authEval, authPrimary);
    }

    // ---------------------------------------------------------------------------------
    // FASE E — 20 testes [Fact] obrigatorios
    // ---------------------------------------------------------------------------------

    [Fact]
    public void ShadowAndAuthorityUseSameEligibilityFunction()
    {
        var (shPass, authPass, authPrimPass) = EvaluateBothShadowAndAuthority(0.92f, 0.45f, 0.45f, 0.40f, 6);
        Assert.True(shPass.WouldBeEligibleForTrSingle);
        Assert.True(authPass.Eligible);
        Assert.Null(authPrimPass);
        Assert.Equal(authPass.AllRejectionReasons, shPass.CanonicalEvaluation.AllRejectionReasons);
        Assert.Equal(
            authPass with { AllRejectionReasons = Array.Empty<string>() },
            shPass.CanonicalEvaluation with { AllRejectionReasons = Array.Empty<string>() });

        var (shFail, authFail, authPrimFail) = EvaluateBothShadowAndAuthority(0.99f, 0.41f, 0.17f, 0.33f, 11);
        Assert.False(shFail.WouldBeEligibleForTrSingle);
        Assert.False(authFail.Eligible);
        Assert.Equal(authPrimFail, shFail.CanonicalEvaluation.PrimaryRejectionReason);
        Assert.Equal(authFail.AllRejectionReasons, shFail.CanonicalEvaluation.AllRejectionReasons);
        Assert.Equal(
            authFail with { AllRejectionReasons = Array.Empty<string>() },
            shFail.CanonicalEvaluation with { AllRejectionReasons = Array.Empty<string>() });
    }

    [Fact]
    public void StateConfidenceThresholdMatchesAuthority()
    {
        var (shBelow, authBelow, primBelow) = EvaluateBothShadowAndAuthority(0.799f, 0.50f, 0.50f, 0.50f, 5);
        Assert.False(shBelow.WouldBeEligibleForTrSingle);
        Assert.False(authBelow.StateConfidencePassed);
        Assert.Equal("STATE_CONF_BELOW_THRESHOLD", primBelow);
        Assert.Equal(primBelow, shBelow.CanonicalEvaluation.PrimaryRejectionReason);

        var (shExact, authExact, _) = EvaluateBothShadowAndAuthority(0.80f, 0.35f, 0.35f, 0.30f, 5);
        Assert.True(shExact.WouldBeEligibleForTrSingle);
        Assert.True(authExact.StateConfidencePassed);
    }

    [Fact]
    public void SectorConfidenceThresholdMatchesAuthority()
    {
        var (shBelow, authBelow, primBelow) = EvaluateBothShadowAndAuthority(0.95f, 0.3499f, 0.50f, 0.50f, 5);
        Assert.False(shBelow.WouldBeEligibleForTrSingle);
        Assert.False(authBelow.SectorConfidencePassed);
        Assert.Equal("SECTOR_CONF_BELOW_THRESHOLD", primBelow);
        Assert.Equal(primBelow, shBelow.CanonicalEvaluation.PrimaryRejectionReason);

        var (shExact, authExact, _) = EvaluateBothShadowAndAuthority(0.80f, 0.35f, 0.35f, 0.30f, 5);
        Assert.True(shExact.WouldBeEligibleForTrSingle);
        Assert.True(authExact.SectorConfidencePassed);
    }

    [Fact]
    public void SpotConfidenceThresholdMatchesAuthority()
    {
        var (shBelow, authBelow, primBelow) = EvaluateBothShadowAndAuthority(0.95f, 0.50f, 0.3499f, 0.50f, 5);
        Assert.False(shBelow.WouldBeEligibleForTrSingle);
        Assert.False(authBelow.SpotConfidencePassed);
        Assert.Equal("SPOT_CONF_BELOW_THRESHOLD", primBelow);
        Assert.Equal(primBelow, shBelow.CanonicalEvaluation.PrimaryRejectionReason);

        var (shExact, authExact, _) = EvaluateBothShadowAndAuthority(0.80f, 0.35f, 0.35f, 0.30f, 5);
        Assert.True(shExact.WouldBeEligibleForTrSingle);
        Assert.True(authExact.SpotConfidencePassed);
    }

    [Fact]
    public void JointMarginThresholdMatchesAuthority()
    {
        var (shBelow, authBelow, primBelow) = EvaluateBothShadowAndAuthority(0.95f, 0.50f, 0.50f, 0.2999f, 5);
        Assert.False(shBelow.WouldBeEligibleForTrSingle);
        Assert.False(authBelow.JointMarginPassed);
        Assert.Equal("JOINT_MARGIN_BELOW_THRESHOLD", primBelow);
        Assert.Equal(primBelow, shBelow.CanonicalEvaluation.PrimaryRejectionReason);

        var (shExact, authExact, _) = EvaluateBothShadowAndAuthority(0.80f, 0.35f, 0.35f, 0.30f, 5);
        Assert.True(shExact.WouldBeEligibleForTrSingle);
        Assert.True(authExact.JointMarginPassed);
    }

    [Fact]
    public void StabilityThresholdMatchesAuthority()
    {
        var (shBelow, authBelow, primBelow) = EvaluateBothShadowAndAuthority(0.95f, 0.50f, 0.50f, 0.50f, 4);
        Assert.False(shBelow.WouldBeEligibleForTrSingle);
        Assert.False(authBelow.StabilityPassed);
        Assert.Equal("STABILITY_BELOW_5_CYCLES", primBelow);
        Assert.Equal(primBelow, shBelow.CanonicalEvaluation.PrimaryRejectionReason);

        var (shExact, authExact, _) = EvaluateBothShadowAndAuthority(0.80f, 0.35f, 0.35f, 0.30f, 5);
        Assert.True(shExact.WouldBeEligibleForTrSingle);
        Assert.True(authExact.StabilityPassed);
    }

    [Fact]
    public void SpotBelowThresholdCannotBeShadowEligible()
    {
        // Caso Spot real observado na reconciliacao Canary30 2B.10.19.1
        var (sh, _, _) = EvaluateBothShadowAndAuthority(
            stateConf: 0.9999796f, sectorConf: 0.41616336f, spotConf: 0.1780337f, jointMargin: 0.3290596f, stability: 11,
            spotIdx: TrARampWaitIndex, spotId: TrARampWaitId, sector: "A", sectorId: 0);
        Assert.False(sh.WouldBeEligibleForTrSingle);
        Assert.False(sh.CanonicalEvaluation.Eligible);
        Assert.False(sh.CanonicalEvaluation.SpotConfidencePassed);
        Assert.Equal("SPOT_CONF_BELOW_THRESHOLD", sh.CanonicalEvaluation.PrimaryRejectionReason);
    }

    [Fact]
    public void SectorBelowThresholdCannotBeShadowEligible()
    {
        // Caso Sector real observado na reconciliacao Canary30 2B.10.19.1
        var (sh, _, _) = EvaluateBothShadowAndAuthority(
            stateConf: 0.98804075f, sectorConf: 0.34231365f, spotConf: 0.26064977f, jointMargin: 0.52953386f, stability: 5,
            spotIdx: TrARampWaitIndex, spotId: TrARampWaitId, sector: "A", sectorId: 0);
        Assert.False(sh.WouldBeEligibleForTrSingle);
        Assert.False(sh.CanonicalEvaluation.Eligible);
        Assert.False(sh.CanonicalEvaluation.SectorConfidencePassed);
        Assert.False(sh.CanonicalEvaluation.SpotConfidencePassed);
        Assert.Contains("SECTOR_CONF_BELOW_THRESHOLD", sh.CanonicalEvaluation.AllRejectionReasons);
        Assert.Contains("SPOT_CONF_BELOW_THRESHOLD", sh.CanonicalEvaluation.AllRejectionReasons);
    }

    [Fact]
    public void MultipleFailedGatesAreAllReported()
    {
        var input = MakeCanonicalInput(
            stateConf: 0.50f,
            sectorConf: 0.20f,
            spotConf: 0.10f,
            jointMargin: 0.10f,
            stability: 2,
            routeCertified: false,
            entryCertified: false);
        var eval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(input);
        Assert.False(eval.Eligible);
        Assert.Contains("STATE_CONF_BELOW_THRESHOLD", eval.AllRejectionReasons);
        Assert.Contains("SECTOR_CONF_BELOW_THRESHOLD", eval.AllRejectionReasons);
        Assert.Contains("SPOT_CONF_BELOW_THRESHOLD", eval.AllRejectionReasons);
        Assert.Contains("JOINT_MARGIN_BELOW_THRESHOLD", eval.AllRejectionReasons);
        Assert.Contains("STABILITY_BELOW_5_CYCLES", eval.AllRejectionReasons);
        Assert.Contains("TR_ROUTE_NOT_CERTIFIED", eval.AllRejectionReasons);
        Assert.Contains("TR_ENTRY_NOT_CERTIFIED", eval.AllRejectionReasons);
    }

    [Fact]
    public void PrimaryRejectionReasonIsDeterministic()
    {
        var input = MakeCanonicalInput(sectorConf: 0.34f, spotConf: 0.26f, jointMargin: 0.52f, stability: 5);
        var e1 = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(input);
        var e2 = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(input);
        Assert.Equal(e1.PrimaryRejectionReason, e2.PrimaryRejectionReason);
        Assert.Equal(e1.AllRejectionReasons, e2.AllRejectionReasons);
        Assert.Equal("SECTOR_CONF_BELOW_THRESHOLD", e1.PrimaryRejectionReason);
    }

    [Fact]
    public void CanonicalEligibleRequiresEveryGate()
    {
        var valid = MakeCanonicalInput();
        Assert.True(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid).Eligible);

        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { RouteParity = false }).Eligible);
        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { TeamDistributionApproved = false }).Eligible);
        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { ReservationAvailable = false }).Eligible);
        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { BudgetMarginMs = null }).Eligible);
        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { BudgetMarginMs = -10.0 }).Eligible);
        Assert.False(PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(valid with { AllCausalFieldsKnown = false }).Eligible);
    }

    [Fact]
    public void Historical146TicksAreCanonicallyRejected()
    {
        string rawCanary = Path.Combine(
            RepoRoot(),
            "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate",
            "tr_single_authority_telemetry_fix_v1", "raw_canary30");
        string shadowPath = Path.Combine(rawCanary, "positioning_v3_tr_shadow_telemetry.jsonl");
        string authPath = Path.Combine(rawCanary, "positioning_v3_tr_single_authority.jsonl");
        Assert.True(File.Exists(shadowPath));
        Assert.True(File.Exists(authPath));

        var authByKey = new Dictionary<(long Round, int Tick, int Slot), JsonElement>();
        foreach (string line in File.ReadLines(authPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.GetProperty("event_type").GetString() != "TR_AUTHORITY_REJECTED") continue;
            var key = (root.GetProperty("runtime_round_instance_id").GetInt64(),
                       root.GetProperty("grant_tick").GetInt32(),
                       root.GetProperty("bot_slot").GetInt32());
            authByKey[key] = root.Clone();
        }

        int eligCount = 0;
        foreach (string line in File.ReadLines(shadowPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.GetProperty("would_be_eligible").GetBoolean()) continue;
            eligCount++;

            var key = (root.GetProperty("runtime_round_instance_id").GetInt64(),
                       root.GetProperty("tick").GetInt32(),
                       root.GetProperty("slot").GetInt32());
            Assert.True(authByKey.TryGetValue(key, out var authRow), $"Missing authority row for {key}");

            float stConf = authRow.GetProperty("state_confidence").GetSingle();
            float secConf = authRow.GetProperty("sector_confidence").GetSingle();
            float spConf = authRow.GetProperty("spot_confidence").GetSingle();
            float jm = authRow.GetProperty("joint_margin").GetSingle();
            int stab = authRow.GetProperty("stability_count").GetInt32();
            double budget = authRow.GetProperty("budget_margin_ms").GetDouble();

            var canon = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
                MakeCanonicalInput(stConf, secConf, spConf, jm, stab, budgetMarginMs: budget,
                    spotIdx: TrARampWaitIndex, spotId: TrARampWaitId, sector: "A"));

            Assert.False(canon.Eligible);
            Assert.True(
                canon.PrimaryRejectionReason == "SPOT_CONF_BELOW_THRESHOLD"
                || canon.PrimaryRejectionReason == "SECTOR_CONF_BELOW_THRESHOLD",
                $"Unexpected primary reason: {canon.PrimaryRejectionReason}");
            Assert.Equal(authRow.GetProperty("fallback_reason").GetString(), canon.PrimaryRejectionReason);
        }

        Assert.Equal(146, eligCount);
    }

    [Fact]
    public void ShadowFalsePositiveCountBecomesZero()
    {
        var cases = new[]
        {
            (0.9999796f, 0.41616336f, 0.1780337f, 0.3290596f, 11),
            (0.98804075f, 0.34231365f, 0.26064977f, 0.52953386f, 5),
            (0.79f, 0.60f, 0.60f, 0.50f, 5),
            (0.95f, 0.60f, 0.60f, 0.29f, 5),
            (0.95f, 0.60f, 0.60f, 0.50f, 4),
        };
        int falsePositives = 0;
        foreach (var (st, sec, sp, jm, stab) in cases)
        {
            var (sh, auth, _) = EvaluateBothShadowAndAuthority(st, sec, sp, jm, stab);
            if (sh.WouldBeEligibleForTrSingle && !auth.Eligible)
                falsePositives++;
        }
        Assert.Equal(0, falsePositives);
    }

    [Fact]
    public void AuthorityDecisionMismatchCountIsZero()
    {
        var grid = new[]
        {
            (0.80f, 0.35f, 0.35f, 0.30f, 5, true, true),
            (0.92f, 0.45f, 0.42f, 0.38f, 7, true, true),
            (0.92f, 0.34f, 0.42f, 0.38f, 7, true, true),
            (0.92f, 0.45f, 0.34f, 0.38f, 7, true, true),
            (0.92f, 0.45f, 0.42f, 0.38f, 7, false, true),
            (0.92f, 0.45f, 0.42f, 0.38f, 7, true, false),
        };
        int mismatches = 0;
        foreach (var (st, sec, sp, jm, stab, rc, ec) in grid)
        {
            var (sh, auth, prim) = EvaluateBothShadowAndAuthority(st, sec, sp, jm, stab, routeCert: rc, entryCert: ec);
            bool authAllowed = prim == null;
            if (sh.WouldBeEligibleForTrSingle != auth.Eligible || auth.Eligible != authAllowed)
                mismatches++;
        }
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public void EntryAndRouteGatesRemainRequired()
    {
        var (shNoRoute, authNoRoute, _) = EvaluateBothShadowAndAuthority(0.95f, 0.50f, 0.50f, 0.50f, 6, routeCert: false);
        Assert.False(shNoRoute.WouldBeEligibleForTrSingle);
        Assert.False(authNoRoute.RoutePassed);

        var (shNoEntry, authNoEntry, _) = EvaluateBothShadowAndAuthority(0.95f, 0.50f, 0.50f, 0.50f, 6, entryCert: false);
        Assert.False(shNoEntry.WouldBeEligibleForTrSingle);
        Assert.False(authNoEntry.EntryPassed);
    }

    [Fact]
    public void C4AndObjectiveRemainFailClosed()
    {
        var carrierEval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(isCarrier: true));
        Assert.False(carrierEval.Eligible);
        Assert.False(carrierEval.C4Passed);
        Assert.Contains(TrC4ObjectiveGate.ReasonCandidateCarriesC4, carrierEval.AllRejectionReasons);

        var objEval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(objectiveActive: true));
        Assert.False(objEval.Eligible);
        Assert.False(objEval.ObjectivePassed);
        Assert.Contains(TrC4ObjectiveGate.ReasonPlantIntentActive, objEval.AllRejectionReasons);
    }

    [Fact]
    public void EntryAndBombCarrierRemainBlocked()
    {
        var entryEval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(role: TrOffensiveRole.ENTRY));
        Assert.False(entryEval.Eligible);
        Assert.False(entryEval.RolePassed);
        Assert.Equal("ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:ENTRY", entryEval.PrimaryRejectionReason);

        var carrierRoleEval = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(role: TrOffensiveRole.BOMB_CARRIER));
        Assert.False(carrierRoleEval.Eligible);
        Assert.False(carrierRoleEval.RolePassed);
        Assert.Equal("ROLE_NOT_AUTHORIZED:BOMB_CARRIER", carrierRoleEval.PrimaryRejectionReason);
    }

    [Fact]
    public void CtSingleBehaviorRemainsUnchanged()
    {
        var ctCfg = PositioningV3AdapterConfig.FromEnvironment(k => k switch
        {
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "true",
            PositioningV3AdapterConfig.EnvAuthorityMode => "CT_SINGLE",
            _ => null
        });
        Assert.True(ctCfg.V3AuthorityEnabled);
        Assert.False(ctCfg.TrSingleAuthorityEnabled);

        var ctDecision = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(new CtSingleCandidateInput());
        Assert.False(ctDecision.AuthorityEnabled);
    }

    [Fact]
    public void FiniteTelemetryContractRemainsGreen()
    {
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.NegativeInfinity));
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.PositiveInfinity));
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.NaN));

        var (valMissing, stMissing) = FiniteTelemetryNumber.NormalizeBudgetMargin(double.NegativeInfinity, hasPreparedRoute: false);
        Assert.Null(valMissing);
        Assert.Equal(FiniteTelemetryNumber.StatusRouteNotPrepared, stMissing);

        var (valNeg, stNeg) = FiniteTelemetryNumber.NormalizeBudgetMargin(-120.5, hasPreparedRoute: true);
        Assert.Equal(-120.5, valNeg);
        Assert.Equal(FiniteTelemetryNumber.StatusFinite, stNeg);
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string candDir = Path.Combine(
            RepoRoot(),
            "training_runs",
            "positioning_v2_real_temporal",
            "positioning_v3_candidate");
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ct_single_extended_canary30_v1"] = "1054c1ae204a132bdd31530ed37978fe3c36be8b4c60cf468b15d48f3b4cf05d",
            ["tr_single_preflight_v1"] = "70996f8a3ab6470e14d24373872a2cd05be73a6c278f32818e63b5966292aef5",
            ["tr_single_same_area_fix_v1"] = "54c7646873e15df4064afecfd77896f63fadb3fba48a804ee23f05efd748a61c",
            ["tr_single_extended_shadow30_v1"] = "afe1aa2c6e4dadbbaca1f9c487ce68008c051c2e64abef5bdff2c4689e492a83",
            ["tr_single_authority_v1"] = "64b58e1b66f6d19da94cceee76b953110bbc278e639dd878b01cffe4c2267f3a",
            ["tr_single_authority_telemetry_fix_v1"] = "c539ff1dabae0dc8ee759b708a0101cc8022d3acf029874b9670123ba4cd495f",
        };
        foreach (var kvp in expected)
        {
            string path = Path.Combine(candDir, kvp.Key, "deliverable_evidence.json");
            Assert.True(File.Exists(path), $"Artefato historico ausente: {path}");
            Assert.Equal(kvp.Value, Sha256FileHex(path));
        }
    }

    // ---------------------------------------------------------------------------------
    // FASE B + FASE F — Semantica de confidences e replay diagnostico de paridade
    // ---------------------------------------------------------------------------------
    [Fact]
    public void DumpConfidenceSemanticsAndParityReplay()
    {
        string outDir = OutDir();
        if (File.Exists(Path.Combine(outDir, "deliverable_evidence.json")))
        {
            return;
        }
        Directory.CreateDirectory(outDir);

        var spotCase = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(0.9999796f, 0.41616336f, 0.1780337f, 0.3290596f, 11, spotIdx: TrARampWaitIndex, spotId: TrARampWaitId, sector: "A"));
        var sectorCase = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(0.98804075f, 0.34231365f, 0.26064977f, 0.52953386f, 5, spotIdx: TrARampWaitIndex, spotId: TrARampWaitId, sector: "A"));
        var exactBound = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(0.80f, 0.35f, 0.35f, 0.30f, 5));
        var aboveBound = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(0.92f, 0.52f, 0.48f, 0.44f, 7));
        var routeFalse = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(routeCertified: false));
        var entryFalse = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(entryCertified: false));
        var c4Carrier = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(isCarrier: true));
        var objActive = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(objectiveActive: true));
        var validSupport = PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(
            MakeCanonicalInput(0.91f, 0.44f, 0.41f, 0.39f, 6, role: TrOffensiveRole.SUPPORT));

        Assert.False(spotCase.Eligible);
        Assert.Equal("SPOT_CONF_BELOW_THRESHOLD", spotCase.PrimaryRejectionReason);
        Assert.False(sectorCase.Eligible);
        Assert.Contains("SECTOR_CONF_BELOW_THRESHOLD", sectorCase.AllRejectionReasons);
        Assert.Contains("SPOT_CONF_BELOW_THRESHOLD", sectorCase.AllRejectionReasons);
        Assert.True(exactBound.Eligible);
        Assert.True(aboveBound.Eligible);
        Assert.False(routeFalse.Eligible);
        Assert.False(entryFalse.Eligible);
        Assert.False(c4Carrier.Eligible);
        Assert.False(objActive.Eligible);
        Assert.True(validSupport.Eligible);

        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        File.WriteAllText(Path.Combine(outDir, "tr_confidence_semantics.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.2",
            phase = "B",
            data_nature = "CODE_AUDIT_AND_CONTRACT",
            spot_confidence_categorical_definition = "SOFTMAX_MASKED_ON_EFFECTIVE_CANDIDATE_MASK_BEFORE_SECTOR_RERANKING",
            canonical_authoritative_source_confirmed = true,
            fields = new
            {
                state_confidence = new
                {
                    source_tensor = "state_logits (7 classes -> masked by CausalStateCandidateMask indices 0..3)",
                    transformation = "ComputeSoftmaxSlice(stateLogits, row*7, 7, CausalStateCandidateMask) + ArgmaxTop2 -> DecodedStateConfidence",
                    raw_value = "rawStateProbs (softmax over 7 causal states)",
                    threshold_value = "v3Pred.DecodedStateConfidence (>= 0.80f)",
                    reranker_value = "pred.DecodedStateConfidence",
                    shadow_emitted_value = "state_confidence = v3Pred.DecodedStateConfidence (and probabilities.decoded_state_conf)",
                    authority_emitted_value = "state_confidence = v3Pred.DecodedStateConfidence",
                },
                sector_confidence = new
                {
                    source_tensor = "next_sector_logits (5 classes: A, B, MID, CT_BASE, TR_BASE)",
                    transformation = "ComputeSoftmaxSlice(nextSectorLogits, row*5, 5, null) + ArgmaxTop2 -> RawNextSectorProbabilities[RawNextSectorId]",
                    raw_value = "rawNextSecProbs[rawNextSecId]",
                    threshold_value = "v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId] (>= 0.35f)",
                    reranker_value = "pred.RawNextSectorProbabilities[pred.RawNextSectorId] (and log-softmax for JointScore)",
                    shadow_emitted_value = "sector_confidence = secConf (previously missing in tr_shadow_telemetry; present in v3_shadow as probabilities.raw_next_sector_top1_prob)",
                    authority_emitted_value = "sector_confidence = secConf",
                },
                spot_confidence = new
                {
                    source_tensor = "spot_logits_masked (53 classes; effectiveMask = teamSideMask & runtimeMask & structuralMask)",
                    transformation = "ComputeSoftmaxSlice(spotLogitsMasked, row*53, 53, effectiveMask)[decSpotIdx] -> DecodedSpotMaskedProbability",
                    raw_value = "rawSpotProbs[decSpotIdx] (DecodedSpotRawProbability); distinct from DecodedSpotMaskedProbability and SectorRenormalizedProbability",
                    threshold_value = "v3Pred.DecodedSpotMaskedProbability (>= 0.35f)",
                    reranker_value = "pred.DecodedSpotMaskedProbability (PlanPreservingSpotReranker checked at line 314; candidates ordered by JointScore within sector)",
                    shadow_emitted_value = "spot_confidence = v3Pred.DecodedSpotMaskedProbability (previously omitted in tr_shadow_telemetry; present in v3_shadow as probabilities.decoded_spot_masked_prob)",
                    authority_emitted_value = "spot_confidence = v3Pred.DecodedSpotMaskedProbability",
                },
                joint_score_margin = new
                {
                    source_tensor = "logpSpotRaw (53 classes) + logpSec (5 classes) over effectiveMask",
                    transformation = "jScore(s) = logpSpotRaw[s] + logpSec[CanonicalSectorIndexOfSpot(s)]; JointScoreMargin = ranked[0].JointScore - ranked[1].JointScore (or 1.0f if count==1)",
                    raw_value = "ranked[0].JointScore - ranked[1].JointScore",
                    threshold_value = "v3Pred.JointScoreMargin (>= 0.30f)",
                    reranker_value = "pred.JointScoreMargin",
                    shadow_emitted_value = "joint_score_margin = v3Pred.JointScoreMargin",
                    authority_emitted_value = "joint_margin = v3Pred.JointScoreMargin",
                },
            }
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "canonical_eligibility_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.2",
            phase = "A_AND_D",
            data_nature = "CONFIG_AND_CONTRACT",
            single_pure_function = "PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility",
            evaluation_type = nameof(TrAuthorityEligibilityEvaluation),
            shared_by = new[]
            {
                "PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly (Shadow TR)",
                "PositioningV3TrSingleAuthorityCoordinator.EvaluateCanonicalEligibility / ValidatePreConditionsReadOnly (Authority TR_SINGLE)",
            },
            frozen_thresholds = new
            {
                state_confidence = PositioningV3TrCanonicalEligibility.MinStateConfidence,
                sector_confidence = PositioningV3TrCanonicalEligibility.MinSectorConfidence,
                spot_confidence = PositioningV3TrCanonicalEligibility.MinSpotConfidence,
                joint_margin = PositioningV3TrCanonicalEligibility.MinJointMargin,
                stability_cycles = PositioningV3TrCanonicalEligibility.RequiredStabilityCycles,
            },
            minimum_required_evaluation_fields = new[]
            {
                "StateConfidencePassed", "SectorConfidencePassed", "SpotConfidencePassed", "JointMarginPassed", "StabilityPassed",
                "RolePassed", "C4Passed", "ObjectivePassed", "RoutePassed", "EntryPassed", "RouteParityPassed",
                "SafeRedirectPassed", "TeamDistributionPassed", "BudgetPassed", "ReservationPassed", "ContextKnown",
                "Eligible", "PrimaryRejectionReason", "AllRejectionReasons",
            },
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "diagnostic_parity_replay.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.2",
            phase = "F",
            data_nature = "SIMULATED",
            real_grants = 0,
            real_leases = 0,
            residue = 0,
            all_passed = !spotCase.Eligible && spotCase.PrimaryRejectionReason == "SPOT_CONF_BELOW_THRESHOLD"
                && !sectorCase.Eligible && sectorCase.AllRejectionReasons.Contains("SECTOR_CONF_BELOW_THRESHOLD") && sectorCase.AllRejectionReasons.Contains("SPOT_CONF_BELOW_THRESHOLD")
                && exactBound.Eligible && aboveBound.Eligible
                && !routeFalse.Eligible && !entryFalse.Eligible && !c4Carrier.Eligible && !objActive.Eligible
                && validSupport.Eligible,
            scenarios = new object[]
            {
                new { name = "real_case_spot_below_threshold", eligible = spotCase.Eligible, primary_reason = spotCase.PrimaryRejectionReason, all_reasons = spotCase.AllRejectionReasons },
                new { name = "real_case_sector_below_threshold", eligible = sectorCase.Eligible, primary_reason = sectorCase.PrimaryRejectionReason, all_reasons = sectorCase.AllRejectionReasons },
                new { name = "all_thresholds_exact_boundary", eligible = exactBound.Eligible, primary_reason = exactBound.PrimaryRejectionReason },
                new { name = "all_thresholds_above_boundary", eligible = aboveBound.Eligible, primary_reason = aboveBound.PrimaryRejectionReason },
                new { name = "route_certified_false", eligible = routeFalse.Eligible, route_passed = routeFalse.RoutePassed, primary_reason = routeFalse.PrimaryRejectionReason },
                new { name = "entry_certified_false", eligible = entryFalse.Eligible, entry_passed = entryFalse.EntryPassed, primary_reason = entryFalse.PrimaryRejectionReason },
                new { name = "c4_carrier_blocked", eligible = c4Carrier.Eligible, c4_passed = c4Carrier.C4Passed, primary_reason = c4Carrier.PrimaryRejectionReason },
                new { name = "objective_active_blocked", eligible = objActive.Eligible, objective_passed = objActive.ObjectivePassed, primary_reason = objActive.PrimaryRejectionReason },
                new { name = "valid_support_candidate", eligible = validSupport.Eligible, primary_reason = validSupport.PrimaryRejectionReason },
            }
        }, jsonOpts));
    }
}
