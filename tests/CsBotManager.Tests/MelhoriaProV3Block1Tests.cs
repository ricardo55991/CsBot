using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriaProV3Block1Tests
{
    private static MapProfileManager LoadMirageProfile()
    {
        var mapManager = new MapProfileManager();
        string repoSrcDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CsBotManager"));
        mapManager.LoadProfile("de_mirage", repoSrcDir);
        return mapManager;
    }

    // =========================================================================
    // T5 — ECONOMIA INIMIGA SEM CONHECIMENTO PRIVILEGIADO (8 CENÁRIOS + GATE T5)
    // =========================================================================

    [Fact]
    public void T5_01_PistolRound_PublicEstimateIdentifiesPistolWithoutPrivateCash()
    {
        var est = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(
            CsTeam.Terrorist, roundNumber: 1, observations: Array.Empty<PublicRoundEconomyObservation>());

        Assert.True(est.IsPistolRound);
        Assert.Equal(BuyState.PISTOL_ROUND, est.EstimatedBuyState);
        Assert.Equal(800, est.EstimatedAverageCash);
        Assert.False(est.IsLikelyEco);
    }

    [Fact]
    public void T5_02_03_LossWithPlant_Vs_LossWithoutPlant_ProducesHigherPublicBudget()
    {
        var lossWithPlant = new[]
        {
            new PublicRoundEconomyObservation(1, CsTeam.CounterTerrorist, BombPlanted: true, CtSurvivorsCount: 3, TrSurvivorsCount: 0)
        };
        var lossWithoutPlant = new[]
        {
            new PublicRoundEconomyObservation(1, CsTeam.CounterTerrorist, BombPlanted: false, CtSurvivorsCount: 4, TrSurvivorsCount: 0)
        };

        var estWithPlant = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.Terrorist, 2, lossWithPlant);
        var estNoPlant = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.Terrorist, 2, lossWithoutPlant);

        Assert.True(estWithPlant.EstimatedAverageCash >= estNoPlant.EstimatedAverageCash + 700,
            $"Expected plant bonus (+$800): withPlant={estWithPlant.EstimatedAverageCash}, noPlant={estNoPlant.EstimatedAverageCash}");
        Assert.Contains("LossWithPlant", estWithPlant.EstimationBasis);
        Assert.Contains("LossNoPlant", estNoPlant.EstimationBasis);
    }

    [Fact]
    public void T5_04_WinWithSurvivors_EstimatesStrongEconomyAndCarriesSurvivors()
    {
        var history = new[]
        {
            new PublicRoundEconomyObservation(1, CsTeam.CounterTerrorist, BombPlanted: false, CtSurvivorsCount: 4, TrSurvivorsCount: 0),
            new PublicRoundEconomyObservation(2, CsTeam.CounterTerrorist, BombPlanted: false, CtSurvivorsCount: 4, TrSurvivorsCount: 0,
                ObservedCtWeapons: new[] { "m4a1_silencer", "m4a1", "mp9", "famas" })
        };

        var est = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.CounterTerrorist, 3, history);

        Assert.Equal(4, est.KnownSurvivorsFromPreviousRound);
        Assert.True(est.IsLikelyFullBuy);
        Assert.False(est.IsLikelyEco);
    }

    [Fact]
    public void T5_05_ProbableForceBuy_OnLastRoundOfHalfWithLowPublicCash()
    {
        // R10 venceu, R11 comprou pesado e perdeu sem plant -> no R12 (último round da metade) força compra
        var history = new[]
        {
            new PublicRoundEconomyObservation(10, CsTeam.CounterTerrorist, BombPlanted: false, CtSurvivorsCount: 4, TrSurvivorsCount: 0),
            new PublicRoundEconomyObservation(11, CsTeam.Terrorist, BombPlanted: true, CtSurvivorsCount: 0, TrSurvivorsCount: 4,
                ObservedCtWeapons: new[] { "m4a1", "m4a1_silencer", "awp" })
        };

        var est = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.CounterTerrorist, 12, history, roundsPerHalf: 12);

        Assert.Equal(BuyState.FORCE_BUY, est.EstimatedBuyState);
        Assert.True(est.IsLikelyForceBuy);
        Assert.False(est.IsLikelyEco);
    }

    [Fact]
    public void T5_06_ProbableEco_AfterResetLossWithHeavySpendObserved()
    {
        // Ganhou R1 e R2, comprou rifles no R3 e perdeu com 0 sobreviventes -> R4 economia quebrada (loss bonus $1400)
        var history = new[]
        {
            new PublicRoundEconomyObservation(1, CsTeam.CounterTerrorist, false, CtSurvivorsCount: 4, TrSurvivorsCount: 0),
            new PublicRoundEconomyObservation(2, CsTeam.CounterTerrorist, false, CtSurvivorsCount: 4, TrSurvivorsCount: 0),
            new PublicRoundEconomyObservation(3, CsTeam.Terrorist, true, CtSurvivorsCount: 0, TrSurvivorsCount: 3,
                ObservedCtWeapons: new[] { "m4a1", "m4a1_silencer", "m4a1", "awp" })
        };

        var est = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.CounterTerrorist, 4, history);

        Assert.True(est.IsLikelyEco, $"Expected CT probable eco after reset loss, got {est.EstimatedBuyState} (${est.EstimatedAverageCash}, basis={est.EstimationBasis})");
    }

    [Fact]
    public void T5_07_ObservedEnemyWeapons_PreventFalseEcoClassificationWhenSurvivorsKeepRifles()
    {
        // Mesmo com derrota e pouco caixa, 3 sobreviventes com rifles/AWP observados não são eco seco
        var history = new[]
        {
            new PublicRoundEconomyObservation(4, CsTeam.Terrorist, BombPlanted: false, CtSurvivorsCount: 3, TrSurvivorsCount: 2,
                ObservedCtWeapons: new[] { "awp", "m4a1_silencer", "m4a1" })
        };

        var est = PublicEnemyEconomyEstimator.EstimateFromPublicObservations(CsTeam.CounterTerrorist, 5, history);

        Assert.Equal(3, est.ObservedRifleOrAwpCount);
        Assert.True(est.ObservedAwp);
        Assert.False(est.IsLikelyEco);
    }

    [Fact]
    public void T5_08_GateT5_MutatingPrivateEnemyCashAndLossBonus_NeverChangesBotDecision()
    {
        var mapManager = LoadMirageProfile();
        var publicHistory = new List<RoundHistoryItem>
        {
            new() { RoundNumber = 1, Winner = CsTeam.CounterTerrorist, SurvivingWinnersCount = 4, CtTacticId = "CT_STANDARD_2_1_2_BALANCED", TrTacticId = "TR_EXEC_B_APARTMENTS_RUSH", AttackedSite = "B" },
            new() { RoundNumber = 2, Winner = CsTeam.Terrorist, SurvivingWinnersCount = 3, PlantedSite = "A", AttackedSite = "A", CtTacticId = "CT_STANDARD_2_1_2_BALANCED", TrTacticId = "TR_EXEC_A_PALACE_RAMP_SPLIT" }
        };

        var ownCtFull = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.CounterTerrorist,
            RoundNumberInHalf = 3,
            PurchaseIntent = BuyState.FULL_BUY,
            FinalBuyState = BuyState.FULL_BUY,
            AverageCashBeforeBuy = 5200,
            LossBonus = 1400,
            AwpCount = 1
        };

        var ownTrFull = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 3,
            PurchaseIntent = BuyState.FULL_BUY,
            FinalBuyState = BuyState.FULL_BUY,
            AverageCashBeforeBuy = 4900,
            LossBonus = 1400,
            AwpCount = 1
        };

        // Economia PRIVADA artificialmente manipulada: cenário A ($0 / eco) vs cenário B ($16000 / 5 AWPs / full buy)
        var enemyPrivateBroke = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 3,
            CashBeforeBuy = 0,
            AverageCashBeforeBuy = 0,
            LossBonus = 1400,
            AwpCount = 0,
            PurchaseIntent = BuyState.FULL_ECO,
            FinalBuyState = BuyState.FULL_ECO
        };
        var enemyPrivateRich = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 3,
            CashBeforeBuy = 80000,
            AverageCashBeforeBuy = 16000,
            LossBonus = 3400,
            AwpCount = 5,
            PurchaseIntent = BuyState.FULL_BUY,
            FinalBuyState = BuyState.FULL_BUY
        };

        var engineA = new TacticalUtilityIglEngine(BotSystemConfig.Default, seed: 777);
        var engineB = new TacticalUtilityIglEngine(BotSystemConfig.Default, seed: 777);
        foreach (var h in publicHistory)
        {
            engineA.RecordRoundOutcome(h);
            engineB.RecordRoundOutcome(h);
        }

        // 1. ScoreCtTactic idêntico em TODAS as táticas CT independente do dinheiro privado TR
        foreach (var bp in engineA.CtCatalog)
        {
            var sA = engineA.ScoreCtTactic(bp, ownCtFull, enemyPrivateBroke, publicHistory);
            var sB = engineB.ScoreCtTactic(bp, ownCtFull, enemyPrivateRich, publicHistory);
            Assert.Equal(sA.FinalScore, sB.FinalScore);
            Assert.Equal(sA.EnemyEconomyAdjustment, sB.EnemyEconomyAdjustment);
        }

        // 2. ScoreTrTactic idêntico em TODAS as táticas TR independente do dinheiro privado CT
        foreach (var bp in engineA.TrCatalog)
        {
            var sA = engineA.ScoreTrTactic(bp, ownTrFull, enemyPrivateBroke, publicHistory);
            var sB = engineB.ScoreTrTactic(bp, ownTrFull, enemyPrivateRich, publicHistory);
            Assert.Equal(sA.FinalScore, sB.FinalScore);
            Assert.Equal(sA.EnemyEconomyAdjustment, sB.EnemyEconomyAdjustment);
        }

        // 3. DecideRoundPlans escolhe exatamente o mesmo plano CT quando só o dinheiro privado TR muda
        var (ctPlanA, _) = engineA.DecideRoundPlans(3, 3, ownCtFull, enemyPrivateBroke, null, null, mapManager, 300);
        var (ctPlanB, _) = engineB.DecideRoundPlans(3, 3, ownCtFull, enemyPrivateRich, null, null, mapManager, 300);
        Assert.Equal(ctPlanA.SelectedTactic, ctPlanB.SelectedTactic);

        // 4. ActualEnemyEconomyForAudit captura a discrepância apenas offline na auditoria
        var econMgr = new EconomyManager();
        var publicEst = PublicEnemyEconomyEstimator.EstimateFromPublicHistory(CsTeam.Terrorist, 3, publicHistory);
        econMgr.RecordEnemyEconomyAuditComparison(publicEst, enemyPrivateRich);
        var audit = Assert.Single(econMgr.GetEnemyEconomyAuditComparisons());
        Assert.Equal(16000, audit.ActualAverageCashBeforeBuy);
        Assert.Equal(Math.Abs(16000 - publicEst.EstimatedAverageCash), audit.CashEstimationAbsError);
    }

    // =========================================================================
    // T6 — SMOKE NA C4 SOMENTE COM COBERTURA REAL (10 CENÁRIOS + GATE T6)
    // =========================================================================

    [Fact]
    public void T6_01_RequestRejected_EntersFailedWithBackoffAndNeverClaimsCoverage()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestRejected(smokerSlot: 2, bombEntityId: 401, reason: "INVENTORY_MISSING", now: 10.0f);

        Assert.Equal(C4SmokeCoverageState.FAILED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(10.5f));
        Assert.False(tracker.IsActiveCoverageConfirmed(12.0f));
        Assert.False(tracker.CanAttemptSmokeRequest(11.0f, out var reason));
        Assert.Equal("RetryBackoffActive", reason);
    }

    [Fact]
    public void T6_02_SmokerDiesBeforeRelease_ClearsPendingAndAllowsRetryAfterBackoff()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(2, "utask_1", "res_1", 401, -400f, -2100f, -170f, now: 10.0f);
        Assert.Equal(C4SmokeCoverageState.REQUESTED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(10.5f));

        bool handled = tracker.RecordSmokerDied(2, now: 10.4f);
        Assert.True(handled);
        Assert.Equal(C4SmokeCoverageState.FAILED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(12.0f));
        Assert.Equal(-1, tracker.GetSnapshot().SmokerSlot);
        Assert.False(tracker.CanAttemptSmokeRequest(11.5f, out _));
        Assert.True(tracker.CanAttemptSmokeRequest(12.5f, out _));
    }

    [Fact]
    public void T6_03_CancelledByCombat_ClearsPendingAndAppliesShortBackoff()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(3, "utask_2", "res_2", 402, -400f, -2100f, -170f, now: 20.0f);
        bool cancelled = tracker.RecordTaskCancelled("utask_2", "res_2", 3, "COMBAT_INTERRUPTION:EnemyVisible", now: 20.3f);

        Assert.True(cancelled);
        Assert.Equal(C4SmokeCoverageState.FAILED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(21.5f));
        Assert.False(tracker.CanAttemptSmokeRequest(21.0f, out _));
        Assert.True(tracker.CanAttemptSmokeRequest(22.5f, out _));
    }

    [Fact]
    public void T6_04_ThrownButNeverDetonated_NeverAssumesCoverageOnTimerExpiration()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(4, "utask_3", "res_3", 403, -400f, -2100f, -170f, now: 30.0f);
        Assert.True(tracker.RecordGrenadeThrown(4, "utask_3", "res_3", "throw_3", now: 30.4f));
        Assert.Equal(C4SmokeCoverageState.THROWN, tracker.State);

        // Mesmo após 2s (onde código antigo assumia +1.2s + 0.8s = 2.0s como "sob smoke"), NÃO confirma!
        Assert.False(tracker.IsActiveCoverageConfirmed(32.5f));
        // Após timeout de voo (6.5s) sem EventSmokegrenadeDetonate -> FAILED, nunca ACTIVE_COVERAGE
        Assert.False(tracker.IsActiveCoverageConfirmed(37.5f));
        Assert.Equal(C4SmokeCoverageState.FAILED, tracker.State);
    }

    [Fact]
    public void T6_05_DetonatedFarFromC4_MarksFailedAndDoesNotCoverBomb()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(4, "utask_4", "res_4", 404, -400f, -2100f, -170f, now: 40.0f);
        tracker.RecordGrenadeThrown(4, "utask_4", "res_4", "throw_4", now: 40.3f);

        // Detona a 320u de distância da C4 (longe!)
        bool near = tracker.RecordSmokeDetonated(4, projectileId: 991, detX: -720f, detY: -2100f, detZ: -170f, now: 41.6f,
            linkedTaskId: "utask_4", linkedReservationId: "res_4", linkedThrowId: "throw_4");

        Assert.False(near);
        Assert.Equal(C4SmokeCoverageState.FAILED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(42.5f));
        Assert.Equal(991, tracker.GetSnapshot().ProjectileId);
        Assert.Contains("EventSmokegrenadeDetonate", tracker.GetSnapshot().DetonationEvent);
    }

    [Fact]
    public void T6_06_07_DetonatedNearC4_ConfirmsCoverageWithFullCausalLinkAndExpiresProperly()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(5, "utask_5", "res_5", 405, -400f, -2100f, -170f, now: 50.0f);
        tracker.RecordGrenadeThrown(5, "utask_5", "res_5", "throw_5", now: 50.3f);

        // Detonação de outro jogador sem vínculo causal NÃO deve contaminar a tarefa
        Assert.False(tracker.RecordSmokeDetonated(9, projectileId: 777, detX: -400f, detY: -2100f, detZ: -170f, now: 51.0f));
        Assert.Equal(C4SmokeCoverageState.THROWN, tracker.State);

        // Detonação real vinculada a 45u da C4
        bool near = tracker.RecordSmokeDetonated(5, projectileId: 888, detX: -445f, detY: -2100f, detZ: -165f, now: 51.5f,
            linkedTaskId: "utask_5", linkedReservationId: "res_5", linkedThrowId: "throw_5");

        Assert.True(near);
        Assert.Equal(C4SmokeCoverageState.DETONATED_NEAR_BOMB, tracker.State);
        // Antes do bloom (0.35s) ainda não é ACTIVE_COVERAGE
        Assert.False(tracker.IsActiveCoverageConfirmed(51.6f));
        // Após bloom (0.35s) confirma ACTIVE_COVERAGE com todos os 6 vínculos preenchidos
        Assert.True(tracker.IsActiveCoverageConfirmed(52.0f));
        var snap = tracker.GetSnapshot();
        Assert.Equal(C4SmokeCoverageState.ACTIVE_COVERAGE, snap.State);
        Assert.Equal("res_5", snap.ReservationId);
        Assert.Equal("utask_5", snap.TaskId);
        Assert.Equal("throw_5", snap.ThrowId);
        Assert.Equal(888, snap.ProjectileId);
        Assert.Equal(405, snap.BombEntityId);
        Assert.Contains("EventSmokegrenadeDetonate", snap.DetonationEvent);

        // Cenário 7: expiração explícita por EventSmokegrenadeExpired
        Assert.True(tracker.RecordSmokeExpired(888, now: 69.0f));
        Assert.Equal(C4SmokeCoverageState.EXPIRED, tracker.State);
        Assert.False(tracker.IsActiveCoverageConfirmed(69.1f));
    }

    [Fact]
    public void T6_08_RetryAfterLegitimateFailure_SucceedsWithoutReEnqueueLoop()
    {
        var tracker = new C4SmokeCoverageTracker();
        tracker.RecordRequestAccepted(2, "utask_a", "res_a", 406, -400f, -2100f, -170f, now: 100.0f);
        // Enquanto REQUESTED, não permite re-enqueue
        Assert.False(tracker.CanAttemptSmokeRequest(100.1f, out _));

        // Falha legítima antes do release
        tracker.RecordTaskCancelled("utask_a", "res_a", 2, "COMBAT_INTERRUPTION", now: 100.2f);
        // Backoff impede loop imediato
        Assert.False(tracker.CanAttemptSmokeRequest(101.0f, out _));
        // Após backoff permite 2ª tentativa legítima
        Assert.True(tracker.CanAttemptSmokeRequest(102.3f, out _));
        tracker.RecordRequestAccepted(3, "utask_b", "res_b", 406, -400f, -2100f, -170f, now: 102.3f);
        tracker.RecordGrenadeThrown(3, "utask_b", "res_b", "throw_b", now: 102.6f);
        Assert.True(tracker.RecordSmokeDetonated(3, 999, -410f, -2100f, -170f, now: 103.8f, "utask_b", "res_b", "throw_b"));
        Assert.True(tracker.IsActiveCoverageConfirmed(104.3f));
        // Uma vez coberta, bloqueia novas tentativas
        Assert.False(tracker.CanAttemptSmokeRequest(105.0f, out var why));
        Assert.Equal("AlreadyCovered", why);
    }

    [Fact]
    public void T6_09_10_DefuseDecision_UsesConfirmedSmokeOnlyAndPreservesSaveInstead()
    {
        var comfortableClock = CtRetakeAndDefuseBrain.EvaluateDefuseClock(bombTimeRemaining: 20.0f, hasKit: true, travelTimeSeconds: 1.0f);
        var hopelessClock = CtRetakeAndDefuseBrain.EvaluateDefuseClock(bombTimeRemaining: 3.5f, hasKit: false, travelTimeSeconds: 2.0f);

        // Cenário 9: com cobertura confirmada -> NormalStick (roll<55) ou SmokeTapAndStepOut (roll>=55)
        Assert.Equal(DefuseAction.NormalStick,
            CtRetakeAndDefuseBrain.SelectDefuseActionForCoverage(comfortableClock, aliveTrs: 1, fakeAttemptsUsed: 0, isConfirmedSmokeCoverage: true, roll0To99: 20));
        Assert.Equal(DefuseAction.SmokeTapAndStepOut,
            CtRetakeAndDefuseBrain.SelectDefuseActionForCoverage(comfortableClock, aliveTrs: 1, fakeAttemptsUsed: 0, isConfirmedSmokeCoverage: true, roll0To99: 70));

        // Cenário 10: sem cobertura confirmada -> decisão defensiva honesta (ClassicFakeTapAndBait / HalfDefuseBait / ColdStick), NUNCA SmokeTapAndStepOut/NormalStick por smoke fictícia
        Assert.Equal(DefuseAction.ClassicFakeTapAndBait,
            CtRetakeAndDefuseBrain.SelectDefuseActionForCoverage(comfortableClock, aliveTrs: 1, fakeAttemptsUsed: 0, isConfirmedSmokeCoverage: false, roll0To99: 20));
        Assert.Equal(DefuseAction.HalfDefuseBait,
            CtRetakeAndDefuseBrain.SelectDefuseActionForCoverage(comfortableClock, aliveTrs: 1, fakeAttemptsUsed: 0, isConfirmedSmokeCoverage: false, roll0To99: 70));

        // Preserva SaveInstead intacto
        Assert.True(hopelessClock.MustSave);
        Assert.Equal(DefuseAction.SaveInstead,
            CtRetakeAndDefuseBrain.SelectDefuseActionForCoverage(hopelessClock, aliveTrs: 1, fakeAttemptsUsed: 0, isConfirmedSmokeCoverage: true, roll0To99: 10));
    }

    // =========================================================================
    // M1 — COUNTER-STRAFE MEDIDO NO INSTANTE DO TIRO (8 CENÁRIOS + GATE M1)
    // =========================================================================

    [Fact]
    public void M1_All8Scenarios_And_GateM1_NoHighSpeedShotReceivesBrakedBeforeShot()
    {
        var ctrl = new ProDuelAndPreAimController();

        // 1. Bot já parado -> ALREADY_STABLE
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordVisualEncounterTick(1, "B1", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 8f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(1, speed2D: 10f, now: 1.08f, weaponName: "ak47", tick: 105);

        // 2. Bot correndo e freando antes do tiro -> BRAKED_BEFORE_SHOT
        ctrl.NotifyPlayerSpawn(2);
        ctrl.RecordVisualEncounterTick(2, "B2", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 210f, now: 1.0f, tick: 100);
        ctrl.RecordBrakeRequested(2, string.Empty, 1.02f);
        ctrl.RecordWinningBrakeIntent(2, "CounterStrafe", 1.02f);
        ctrl.RecordVisualEncounterTick(2, "B2", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 30f, now: 1.06f, tick: 104);
        ctrl.RecordShotFired(2, speed2D: 28f, now: 1.08f, weaponName: "ak47", tick: 105);

        // 3. Contraexemplo V3: Bot freia (50 u/s), REACELERA e dispara (160 u/s > 78 u/s) -> REACCELERATED_BEFORE_SHOT (NUNCA BrakedBeforeShot!)
        ctrl.NotifyPlayerSpawn(3);
        ctrl.RecordVisualEncounterTick(3, "B3", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 190f, now: 1.0f, tick: 100);
        ctrl.RecordVisualEncounterTick(3, "B3", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 50f, now: 1.05f, tick: 103);
        ctrl.RecordShotFired(3, speed2D: 160f, now: 1.12f, weaponName: "ak47", tick: 108);

        // 3b. Caso real da M4A1 do snapshot histórico: contato a 8.1 u/s, disparo a 115 u/s > 78 u/s -> REACCELERATED_BEFORE_SHOT
        ctrl.NotifyPlayerSpawn(13);
        ctrl.RecordVisualEncounterTick(13, "B13", 10, "weapon_m4a1_silencer", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 8.1f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(13, speed2D: 115f, now: 1.15f, weaponName: "m4a1_silencer", tick: 110);

        // 4. Bot dispara correndo sem nunca baixar do limite -> SHOT_WHILE_MOVING
        ctrl.NotifyPlayerSpawn(4);
        ctrl.RecordVisualEncounterTick(4, "B4", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 215f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(4, speed2D: 205f, now: 1.06f, weaponName: "ak47", tick: 104);

        // 5. Bot troca de arma: contato com AK (78 u/s) a 300u, troca para MP9 (215 u/s) e dispara a 150 u/s -> usa perfil da WeaponAtFirstShot!
        ctrl.NotifyPlayerSpawn(5);
        ctrl.RecordVisualEncounterTick(5, "B5", 10, "weapon_ak47", 0, 0, 0, 0, 64, 300, 0, 64, botSpeed2D: 220f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(5, speed2D: 150f, now: 1.10f, weaponName: "mp9", tick: 106);

        // 6. Bot não dispara -> NO_SHOT
        ctrl.NotifyPlayerSpawn(6);
        ctrl.RecordVisualEncounterTick(6, "B6", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 180f, now: 1.0f, tick: 100);

        // 7. Evento não balístico (molotov/HE) -> NON_FIREARM_EVENT, FirstShotAt continua null!
        ctrl.NotifyPlayerSpawn(7);
        ctrl.RecordVisualEncounterTick(7, "B7", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 180f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(7, speed2D: 40f, now: 1.05f, weaponName: "molotov", tick: 103);
        ctrl.RecordShotFired(7, speed2D: 40f, now: 1.07f, weaponName: "hegrenade", tick: 104);

        // 8. Interrupção por objetivo crítico -> INTERRUPTED_BY_OBJECTIVE
        ctrl.NotifyPlayerSpawn(8);
        ctrl.RecordVisualEncounterTick(8, "B8", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 180f, now: 1.0f, tick: 100);
        ctrl.RecordInterruptedByObjective(8, 1.05f);

        var recs = ctrl.GetAllEncounterSnapshots().ToDictionary(r => r.BotSlot);

        Assert.Equal(CounterStrafeOutcome.AlreadyStable, recs[1].StrafeOutcome);
        Assert.False(recs[1].CounterStrafeBraked);

        Assert.Equal(CounterStrafeOutcome.BrakedBeforeShot, recs[2].StrafeOutcome);
        Assert.True(recs[2].CounterStrafeBraked);
        Assert.Equal("CounterStrafe", recs[2].WinningBrakeIntent);
        Assert.Equal(28f, recs[2].SpeedAtFirstShot);
        Assert.Equal(105, recs[2].FirstShotTick);
        Assert.Equal("ak47", recs[2].WeaponAtFirstShot);

        Assert.Equal(CounterStrafeOutcome.ReacceleratedBeforeShot, recs[3].StrafeOutcome);
        Assert.False(recs[3].CounterStrafeBraked);
        Assert.Equal(50f, recs[3].LowestSpeedBeforeShot);
        Assert.Equal(160f, recs[3].SpeedAtFirstShot);

        Assert.Equal(CounterStrafeOutcome.ReacceleratedBeforeShot, recs[13].StrafeOutcome);
        Assert.False(recs[13].CounterStrafeBraked);

        Assert.Equal(CounterStrafeOutcome.ShotWhileMoving, recs[4].StrafeOutcome);
        Assert.False(recs[4].CounterStrafeBraked);

        Assert.True(recs[5].WeaponSwitchedBeforeFirstShot);
        Assert.Equal("mp9", recs[5].WeaponAtFirstShot);
        Assert.Equal(CounterStrafeOutcome.BrakedBeforeShot, recs[5].StrafeOutcome); // 220 -> 150 <= 215 (MP9 close)

        Assert.Equal(CounterStrafeOutcome.NoShot, recs[6].StrafeOutcome);
        Assert.Null(recs[6].FirstShotAt);

        Assert.Equal(CounterStrafeOutcome.NonFirearmEvent, recs[7].StrafeOutcome);
        Assert.Null(recs[7].FirstShotAt);
        Assert.Null(recs[7].FirstShotTick);
        Assert.Equal(2, recs[7].NonFirearmEventCount);

        Assert.Equal(CounterStrafeOutcome.InterruptedByObjective, recs[8].StrafeOutcome);

        // GATE M1 invariante absoluto sobre todos os registros
        foreach (var r in recs.Values)
        {
            if (r.StrafeOutcome == CounterStrafeOutcome.BrakedBeforeShot)
            {
                Assert.True(r.SpeedAtFirstShot.HasValue && r.FirstShotMaxSafeSpeed.HasValue);
                Assert.True(r.SpeedAtFirstShot!.Value <= r.FirstShotMaxSafeSpeed!.Value,
                    $"GATE M1 violado em slot {r.BotSlot}: shot={r.SpeedAtFirstShot}, max={r.FirstShotMaxSafeSpeed}");
            }
        }
    }

    [Fact]
    public void M1_SpeedUnavailable_PreservesRawEventAndNeverCountsAsStableOrBraked()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(9);
        ctrl.RecordVisualEncounterTick(9, "B9", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 180f, now: 1.0f, tick: 100);
        ctrl.RecordShotFired(9, speed2D: 0f, now: 1.08f, weaponName: "ak47", tick: 105, speedValid: false);

        var rec = Assert.Single(ctrl.GetAllEncounterSnapshots());
        Assert.Equal(CounterStrafeOutcome.SpeedUnavailable, rec.StrafeOutcome);
        Assert.Equal("SPEED_UNAVAILABLE", ProDuelAndPreAimController.ToCanonicalStrafeOutcomeLabel(rec.StrafeOutcome));
        Assert.False(rec.CounterStrafeBraked);
        Assert.Null(rec.SpeedAtFirstShot);
        Assert.Equal(1, rec.FirearmShotCount);
        Assert.Equal(0, rec.MovingShotCount);

        using var snap = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        var cs = snap.RootElement.GetProperty("counter_strafe_causal");
        Assert.Equal(0, cs.GetProperty("needed_brake_and_fired").GetInt32());
        Assert.Equal(0, cs.GetProperty("braked_before_shot").GetInt32());
        Assert.Equal(1, cs.GetProperty("counts_by_canonical_outcome").GetProperty("SPEED_UNAVAILABLE").GetInt32());
    }

    // =========================================================================
    // M4 — TELEMETRIA DE MIRA E COMBATE (10 CENÁRIOS + GATE M4)
    // =========================================================================

    [Fact]
    public void M4_All10Scenarios_PopulationsStorageNonZeroAbsenceAndRoundReset()
    {
        var ctrl = new ProDuelAndPreAimController();

        // 1. Humano causa dano (população HumanPlayer)
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordShotFired(1, 10f, 1.00f, weaponName: "ak47", tick: 100, actorPopulation: CombatActorPopulation.HumanPlayer);
        ctrl.RecordDamageHit(1, 20, 108, 1, 1.00f, weaponName: "ak47", tick: 100,
            attackerPopulation: CombatActorPopulation.HumanPlayer, victimPopulation: CombatActorPopulation.NativeBot, distanceUnits: 620f);
        ctrl.RecordDeathOutcome(1, 20, 1.01f, weaponName: "ak47", isHeadshot: true, tick: 101,
            killerPopulation: CombatActorPopulation.HumanPlayer, victimPopulation: CombatActorPopulation.NativeBot, distanceUnits: 620f);

        // 2. Bot nativo causa dano (população NativeBot)
        ctrl.NotifyPlayerSpawn(2);
        ctrl.RecordShotFired(2, 15f, 2.00f, weaponName: "m4a1", tick: 200, actorPopulation: CombatActorPopulation.NativeBot);
        ctrl.RecordDamageHit(2, 21, 33, 2, 2.00f, weaponName: "m4a1", tick: 200,
            attackerPopulation: CombatActorPopulation.NativeBot, victimPopulation: CombatActorPopulation.ControlledBot, distanceUnits: 510f);

        // 3. Bot controlado causa dano + 6. Perfuração dupla (1 tiro, 2 vítimas)
        ctrl.NotifyPlayerSpawn(3);
        ctrl.RecordPreContactAimTick(3, eyeYawDeg: 4f, eyePitchDeg: -2f, now: 2.90f, tick: 290, stance: "HoldSpot", movementSpeed: 0f);
        ctrl.RecordVisualEncounterTick(3, "Bot3", 22, "weapon_awp", 0, 0, 0, 0, 64, 800, 0, 64, 0f, now: 3.00f,
            botControlledByCsBot: true, tick: 300, stance: "Standing", actorPopulation: CombatActorPopulation.ControlledBot);
        ctrl.RecordShotFired(3, 0f, 3.05f, weaponName: "awp", tick: 305, actorPopulation: CombatActorPopulation.ControlledBot);
        ctrl.RecordDamageHit(3, 22, 110, 2, 3.05f, weaponName: "awp", tick: 305,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.NativeBot, distanceUnits: 800f);
        ctrl.RecordDamageHit(3, 23, 85, 2, 3.05f, weaponName: "awp", tick: 305,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.NativeBot, distanceUnits: 860f);

        // 4. Dano de HE e 5. Dano de Molotov (não balísticos)
        ctrl.RecordDamageHit(3, 24, 42, 0, 3.50f, weaponName: "hegrenade", tick: 350,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.NativeBot);
        ctrl.RecordDamageHit(3, 24, 15, 0, 3.60f, weaponName: "inferno", tick: 360,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.NativeBot);

        // Fogo amigo excluído das métricas de combate
        ctrl.RecordDamageHit(3, 4, 20, 2, 3.70f, weaponName: "ak47", tick: 370,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.ControlledBot, isFriendlyFire: true);

        // 7. Evento atrasado (fora da janela de ticks -> UnattributedNoRecentShot)
        ctrl.RecordDamageHit(3, 25, 27, 2, 9.00f, weaponName: "awp", tick: 900,
            attackerPopulation: CombatActorPopulation.ControlledBot, victimPopulation: CombatActorPopulation.NativeBot);

        // 8. Amostra pré-contato ausente (bot 4 nunca teve RecordPreContactAimTick -> MISSING, AimYawError == null, NUNCA 0!)
        ctrl.NotifyPlayerSpawn(4);
        ctrl.RecordVisualEncounterTick(4, "Bot4", 26, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, 150f, now: 4.00f,
            botControlledByCsBot: true, tick: 400, stance: "Standing", actorPopulation: CombatActorPopulation.ControlledBot);

        // 9. Exportações acumuladas (snapshot_metadata previne soma indevida entre exportações)
        using var snap1 = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        // 10. Reset de round
        ctrl.ResetForRound();
        using var snap2 = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));

        var meta1 = snap1.RootElement.GetProperty("snapshot_metadata");
        var meta2 = snap2.RootElement.GetProperty("snapshot_metadata");
        Assert.Equal(meta1.GetProperty("session_id").GetString(), meta2.GetProperty("session_id").GetString());
        Assert.True(meta2.GetProperty("do_not_sum_across_exports").GetBoolean());
        Assert.Equal(1, meta1.GetProperty("export_sequence").GetInt32());
        Assert.Equal(2, meta2.GetProperty("export_sequence").GetInt32());
        Assert.Equal(0, meta1.GetProperty("round_resets_observed").GetInt32());
        Assert.Equal(1, meta2.GetProperty("round_resets_observed").GetInt32());

        // Separação de populações verificada
        var pops = snap2.RootElement.GetProperty("population_breakdown");
        Assert.Equal(1, pops.GetProperty("HumanPlayer").GetProperty("firearm_shots_fired").GetInt64());
        Assert.Equal(1, pops.GetProperty("HumanPlayer").GetProperty("headshot_kills_firearm").GetInt64());
        Assert.Equal(1, pops.GetProperty("NativeBot").GetProperty("damage_events_firearm").GetInt64());
        Assert.Equal(JsonValueKind.Null, pops.GetProperty("NativeBot").GetProperty("headshot_kill_ratio").ValueKind); // 0 kills -> N/A (null)

        var controlled = pops.GetProperty("ControlledBot");
        Assert.Equal(1, controlled.GetProperty("firearm_shots_fired").GetInt64());
        Assert.Equal(1, controlled.GetProperty("unique_shots_with_damage").GetInt64());
        Assert.Equal(1, controlled.GetProperty("multiple_victims_same_shot").GetInt64());
        Assert.Equal(2, controlled.GetProperty("damage_events_non_firearm").GetInt64()); // HE + molotov
        Assert.Equal(1, controlled.GetProperty("damage_events_unattributed").GetInt64()); // evento atrasado
        Assert.Equal(1, controlled.GetProperty("damage_events_friendly_fire_excluded").GetInt64());
        Assert.Equal(1, controlled.GetProperty("pre_contact_valid_samples").GetInt32()); // Bot3
        Assert.Equal(1, controlled.GetProperty("pre_contact_missing_samples").GetInt32()); // Bot4

        // Verifica amostra ausente nunca virou zero
        var enc4 = ctrl.GetAllEncounterSnapshots().First(e => e.BotSlot == 4);
        Assert.Equal("MISSING", enc4.PreContactSampleStatus);
        Assert.Null(enc4.AimYawError);
        Assert.Null(enc4.AimPitchError);
        Assert.Null(enc4.SampleAgeMs);

        // Verifica amostra válida de Bot3 (HoldSpot) preservou idade e erro angular
        var enc3 = ctrl.GetAllEncounterSnapshots().First(e => e.BotSlot == 3);
        Assert.Equal("VALID", enc3.PreContactSampleStatus);
        Assert.Equal(290, enc3.PreContactSampleTick);
        Assert.Equal(100f, enc3.SampleAgeMs);
        Assert.Equal("HoldSpot", enc3.Stance);

        // Verifica metadados explícitos de armazenamento (sem truncamento silencioso)
        var storage = snap2.RootElement.GetProperty("sample_storage");
        Assert.True(storage.GetProperty("damage_events").GetProperty("TotalEvents").GetInt64() >= 6);
        Assert.Equal(0, storage.GetProperty("damage_events").GetProperty("DroppedSamples").GetInt64());
        Assert.False(string.IsNullOrWhiteSpace(storage.GetProperty("finished_events").GetProperty("SamplingPolicy").GetString()));
    }

    // =========================================================================
    // T8 — ECONOMIA EM MR12, MR15 E OVERTIME + SUFICIÊNCIA PÓS-COMPRA (10 CENÁRIOS)
    // =========================================================================

    [Fact]
    public void T8_01_02_03_04_05_MatchFormatContext_HandlesMr12Mr15AndOvertimeCorrectly()
    {
        // 1. MR12 preservado sem regressão
        var mr12R1 = MatchFormatContext.Resolve(1, roundsPerHalf: 12);
        var mr12R2 = MatchFormatContext.Resolve(2, roundsPerHalf: 12);
        var mr12R12 = MatchFormatContext.Resolve(12, roundsPerHalf: 12);
        var mr12R13 = MatchFormatContext.Resolve(13, roundsPerHalf: 12);
        var mr12R14 = MatchFormatContext.Resolve(14, roundsPerHalf: 12);
        var mr12R24 = MatchFormatContext.Resolve(24, roundsPerHalf: 12);

        Assert.True(mr12R1.IsPistolRound && mr12R13.IsPistolRound);
        Assert.True(mr12R2.IsPostPistol && mr12R14.IsPostPistol);
        Assert.True(mr12R12.IsLastRoundOfHalf && mr12R24.IsLastRoundOfHalf);
        Assert.False(mr12R24.IsOvertime);

        // 2. MR15: R12 NÃO é último round da metade; R15 e R30 são! R16 é pistol; R17 é pós-pistol!
        var mr15R12 = MatchFormatContext.Resolve(12, roundsPerHalf: 15);
        var mr15R15 = MatchFormatContext.Resolve(15, roundsPerHalf: 15);
        var mr15R16 = MatchFormatContext.Resolve(16, roundsPerHalf: 15);
        var mr15R17 = MatchFormatContext.Resolve(17, roundsPerHalf: 15);
        var mr15R30 = MatchFormatContext.Resolve(30, roundsPerHalf: 15);

        Assert.False(mr15R12.IsLastRoundOfHalf);
        Assert.True(mr15R15.IsLastRoundOfHalf && mr15R30.IsLastRoundOfHalf);
        Assert.True(mr15R16.IsPistolRound);
        Assert.True(mr15R17.IsPostPistol);

        // 3. Último round da metade força compra em MR15 (R15) mas NÃO no R12 de MR15 (onde eco para próximo round faz sentido)
        Assert.Equal(BuyState.FULL_ECO,
            EconomyManager.DeterminePreBuyIntent(CsTeam.CounterTerrorist, 12, avgCash: 2500, lossBonus: 2400, savedPrimaryCount: 0, preBuyEquipmentValue: 1000, roundsPerHalf: 15));
        Assert.Equal(BuyState.FORCE_BUY,
            EconomyManager.DeterminePreBuyIntent(CsTeam.CounterTerrorist, 15, avgCash: 2500, lossBonus: 2400, savedPrimaryCount: 0, preBuyEquipmentValue: 1000, roundsPerHalf: 15));

        // 4. Pós-pistol em MR15 (R17) não dispara FULL_ECO automático por avgCash+lossBonus
        Assert.Equal(BuyState.FORCE_BUY,
            EconomyManager.DeterminePreBuyIntent(CsTeam.Terrorist, 17, avgCash: 2200, lossBonus: 2400, savedPrimaryCount: 0, preBuyEquipmentValue: 1000, roundsPerHalf: 15));

        // 5. Overtime (R25 em MR12+OT3): NUNCA é PISTOL_ROUND! R27 é último round da metade OT -> FORCE_BUY se sem full buy!
        var otR25 = MatchFormatContext.Resolve(25, roundsPerHalf: 12, overtimeRoundsPerHalf: 3);
        var otR27 = MatchFormatContext.Resolve(27, roundsPerHalf: 12, overtimeRoundsPerHalf: 3);
        Assert.True(otR25.IsOvertime);
        Assert.False(otR25.IsPistolRound);
        Assert.Equal(1, otR25.RoundInHalf);
        Assert.True(otR27.IsLastRoundOfHalf);
        Assert.Equal(BuyState.FULL_BUY,
            EconomyManager.DeterminePreBuyIntent(CsTeam.CounterTerrorist, 25, avgCash: 10000, lossBonus: 1400, savedPrimaryCount: 0, preBuyEquipmentValue: 1000, roundsPerHalf: 12, overtimeRoundsPerHalf: 3));
        Assert.Equal(BuyState.FORCE_BUY,
            EconomyManager.DeterminePreBuyIntent(CsTeam.CounterTerrorist, 27, avgCash: 2600, lossBonus: 1900, savedPrimaryCount: 0, preBuyEquipmentValue: 1000, roundsPerHalf: 12, overtimeRoundsPerHalf: 3));
    }

    [Fact]
    public void T8_06_07_08_PostBuyReadiness_DistinguishesUtilityShortageKitShortageAndTacticalFullBuy()
    {
        var mapManager = LoadMirageProfile();
        var engine = new TacticalUtilityIglEngine(BotSystemConfig.Default, seed: 11);

        // 6. Full buy TR de rifles SEM smokes -> UTILITY_SHORTAGE, não equipado para execute estruturado, e ValidateOrDowngradeTrPlanPostBuy degrada!
        var trRiflesNoSmokes = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 5,
            CompletionState = BuyCompletionState.STABILIZED,
            PrimaryWeaponCount = 5,
            RifleCount = 5,
            ArmorCount = 5,
            EquipmentValueAfterBuy = 20000,
            SmokeCount = 0,
            FlashCount = 0,
            MolotovCount = 0,
            UtilityValue = 0
        };
        Assert.Equal(BuyState.FULL_BUY, EconomyManager.ClassifyPostBuySnapshot(trRiflesNoSmokes));
        Assert.Equal(PostBuyTacticalReadiness.UTILITY_SHORTAGE, trRiflesNoSmokes.TacticalReadiness);
        Assert.True(trRiflesNoSmokes.HasUtilityShortage);
        Assert.False(trRiflesNoSmokes.IsTacticallyEquippedForStructuredExecute);

        var execPlan = engine.TryMaterializeById(CsTeam.Terrorist, "TR_EXEC_A_PALACE_RAMP_SPLIT", 5, 5, null, mapManager, 500, TacticalDecisionSource.UTILITY_AI_ENGINE)!;
        var downgradeRes = engine.ValidateOrDowngradeTrPlanPostBuy(execPlan, trRiflesNoSmokes, null, mapManager, 500);
        Assert.False(downgradeRes.RequirementsMet);
        Assert.Contains("UTILITY_SHORTAGE", downgradeRes.Reason);
        Assert.NotEqual("TR_EXEC_A_PALACE_RAMP_SPLIT", downgradeRes.ActiveTacticId);

        // 6b. Full buy TR taticamente equipado -> FULL_BUY_TACTICALLY_EQUIPPED
        var trTacticalFull = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 5,
            CompletionState = BuyCompletionState.STABILIZED,
            PrimaryWeaponCount = 5,
            RifleCount = 5,
            ArmorCount = 5,
            EquipmentValueAfterBuy = 22500,
            SmokeCount = 3,
            FlashCount = 4,
            MolotovCount = 2,
            UtilityValue = 2500
        };
        Assert.Equal(BuyState.FULL_BUY, EconomyManager.ClassifyPostBuySnapshot(trTacticalFull));
        Assert.Equal(PostBuyTacticalReadiness.FULL_BUY_TACTICALLY_EQUIPPED, trTacticalFull.TacticalReadiness);
        Assert.True(trTacticalFull.IsTacticallyEquippedForStructuredExecute);

        // 7. Full buy CT com utilitárias mas SEM kits -> KIT_SHORTAGE
        var ctNoKits = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.CounterTerrorist,
            RoundNumberInHalf = 6,
            CompletionState = BuyCompletionState.STABILIZED,
            PrimaryWeaponCount = 5,
            RifleCount = 4,
            AwpCount = 1,
            ArmorCount = 5,
            EquipmentValueAfterBuy = 24000,
            SmokeCount = 3,
            FlashCount = 3,
            MolotovCount = 1,
            DefuseKitCount = 0,
            UtilityValue = 2100
        };
        Assert.Equal(BuyState.FULL_BUY, EconomyManager.ClassifyPostBuySnapshot(ctNoKits));
        Assert.Equal(PostBuyTacticalReadiness.KIT_SHORTAGE, ctNoKits.TacticalReadiness);
        Assert.True(ctNoKits.HasKitShortage);
        Assert.False(ctNoKits.IsTacticallyEquippedForStructuredExecute);

        // 8. Force buy TR com suporte de utilitárias (3 SMGs/Galils + 3 smokes + 2 flashes)
        var trForceWithSupport = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            RoundNumberInHalf = 4,
            CompletionState = BuyCompletionState.STABILIZED,
            PurchaseIntent = BuyState.FORCE_BUY,
            PrimaryWeaponCount = 3,
            SmgCount = 3,
            ArmorCount = 4,
            AverageCashAfterBuy = 400,
            EquipmentValueAfterBuy = 11200,
            SmokeCount = 3,
            FlashCount = 2,
            MolotovCount = 1,
            UtilityValue = 1700
        };
        Assert.Equal(BuyState.FORCE_BUY, EconomyManager.ClassifyPostBuySnapshot(trForceWithSupport));
        Assert.Equal(PostBuyTacticalReadiness.NON_FULL_BUY, trForceWithSupport.TacticalReadiness);
        Assert.False(trForceWithSupport.HasUtilityShortage);
    }

    [Fact]
    public void T8_09_10_HalfSwitchAndRestartedRound_ResetEconomyContextProperly()
    {
        // 9. Mudança de lado (R13 em MR12): histórico da 1ª metade NÃO contamina o R13 nem o R14
        var estimator = new PublicEnemyEconomyEstimator();
        estimator.RecordPublicRoundEnd(new PublicRoundEconomyObservation(12, CsTeam.Terrorist, true, CtSurvivorsCount: 0, TrSurvivorsCount: 5,
            ObservedTrWeapons: new[] { "ak47", "awp", "ak47", "ak47", "ak47" }));

        var r13Est = estimator.EstimateForRound(CsTeam.Terrorist, roundNumber: 13, roundsPerHalf: 12);
        Assert.True(r13Est.IsPistolRound);
        Assert.Equal(800, r13Est.EstimatedAverageCash);
        Assert.Equal(0, r13Est.KnownSurvivorsFromPreviousRound);

        // 10. Round reiniciado: regravar o mesmo RoundNumber substitui sem duplicar; round <= 0 -> NOT_APPLICABLE
        estimator.RecordPublicRoundEnd(new PublicRoundEconomyObservation(13, CsTeam.CounterTerrorist, false, CtSurvivorsCount: 4, TrSurvivorsCount: 0));
        estimator.RecordPublicRoundEnd(new PublicRoundEconomyObservation(13, CsTeam.Terrorist, true, CtSurvivorsCount: 0, TrSurvivorsCount: 5));
        var r14Est = estimator.EstimateForRound(CsTeam.Terrorist, roundNumber: 14, roundsPerHalf: 12);
        Assert.Equal(5, r14Est.KnownSurvivorsFromPreviousRound);
        Assert.Equal(BuyState.NOT_APPLICABLE,
            EconomyManager.DeterminePreBuyIntent(CsTeam.Terrorist, 0, 5000, 1400, 0, 0));
    }
}
