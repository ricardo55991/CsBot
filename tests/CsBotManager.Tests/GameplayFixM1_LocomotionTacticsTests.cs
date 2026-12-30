using System;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Tactics;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Black-box acceptance & regression tests for Milestone M1 (SPEC.md §1 Items 1, 2, 4, 5, 6, 8).
/// </summary>
public sealed class GameplayFixM1_LocomotionTacticsTests
{
    private static string FindRepoRoot()
    {
        string current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current) && !File.Exists(Path.Combine(current, "AGENTS.md")))
        {
            string? parent = Directory.GetParent(current)?.FullName;
            if (parent == current) break;
            current = parent ?? string.Empty;
        }
        return current;
    }

    private static MapProfileManager LoadMirageProfile()
    {
        var mapMgr = new MapProfileManager();
        mapMgr.LoadProfile("de_mirage", AppContext.BaseDirectory);
        return mapMgr;
    }

    // Item 1a: "ct_spawn_safe" resolve para spot seguro e SelectTacticalSaveEscapeSpot evita cruzar <= 750u da C4 plantada
    [Fact]
    public void Item1_CtSpawnSafeAndSaveEscape_AvoidsPlantedBombHazardRadius()
    {
        var mapMgr = LoadMirageProfile();
        var safeSpot = mapMgr.GetSpotById("ct_spawn_safe");

        Assert.NotNull(safeSpot);
        Assert.False(string.IsNullOrWhiteSpace(safeSpot!.Id));
        Assert.Equal("CT", safeSpot.Side, StringComparer.OrdinalIgnoreCase);

        // Bomb plantada no Bomb B (-1850, 350, -160), CT no Mercado (-1850, -50, -160)
        float bombX = -1850f, bombY = 350f, bombZ = -160f;
        var chosen = BotLocomotionDriver.SelectTacticalSaveEscapeSpot(
            curX: -1850f, curY: -50f, curZ: -160f,
            bombX: bombX, bombY: bombY, bombZ: bombZ,
            mapProfileManager: mapMgr);

        Assert.NotNull(chosen);
        float distChosenToBomb = MathF.Sqrt(MathF.Pow(chosen.X - bombX, 2) + MathF.Pow(chosen.Y - bombY, 2));
        Assert.True(distChosenToBomb > 750f, $"Save escape spot {chosen.Id} must clear planted bomb hazard (>750u), got {distChosenToBomb:F1}u");
    }

    // Item 1b: Separação estrita entre pista sonora (áudio) e contato visual confirmado (FOV + SpottedByMask)
    [Fact]
    public void Item1_AudioCueWithoutVisualLos_DoesNotTriggerVisionSpotted()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(1);

        var listenerPos = new GroundOrigin(-1850f, -50f, -160f); // Mercado
        var enemyBehindWall = new GroundOrigin(-1920f, 380f, -160f); // Sem SpottedByMask / atrás de parede

        intel.RecordSoundForEligibleListeners(
            sourceSlot: 9,
            sourceTeam: CsTeam.Terrorist,
            sourceOrigin: enemyBehindWall,
            sectorId: "tapete_b",
            kind: AudioCueKind.Footstep,
            audibleRangeUnits: 900f,
            now: 12.0f,
            aliveListeners: new[] { (Slot: 2, Team: CsTeam.CounterTerrorist, Origin: listenerPos) });

        var visualSample = intel.EvaluateCandidatePure(
            observerSlot: 2,
            observerTeam: CsTeam.CounterTerrorist,
            observerOrigin: listenerPos,
            observerYawDeg: 90f,
            observerBlind: false,
            candidateSlot: 9,
            candidateOrigin: enemyBehindWall,
            candidateDucked: false,
            spottedBySlotBit: false,
            spottedByIndexMinusOneBit: false,
            occludedBySmoke: false,
            candidateSectorId: "tapete_b",
            now: 12.1f,
            currentTick: 774);

        Assert.False(visualSample.VisualConfirmed);
        var audioCues = intel.GetFreshHostileAudioCues(listenerSlot: 2, listenerTeam: CsTeam.CounterTerrorist, now: 12.1f);
        Assert.NotEmpty(audioCues);

        // HasConfirmedVisualContactPure e EvaluateVisualVsAudioAdrenalinePure nunca promovem áudio puro a Vision_Spotted
        Assert.False(TacticalCalloutSystem.HasConfirmedVisualContactPure(
            isObserverBlind: false, isInFov: true, isSpottedByMask: false, smokeBlocking: false, dist3D: 430f));

        var adrenalineFromAudioOnly = MicroMoveEngine.EvaluateVisualVsAudioAdrenalinePure(
            isEnemyVisible: false,
            hasConfirmedVisualContact: false,
            hasRecentSectorAudio: true,
            hasNearbyCombatAllyAudio: false,
            hasActiveHotzone: false);
        Assert.NotEqual(AdrenalineTriggerType.Vision_Spotted, adrenalineFromAudioOnly);
        Assert.Equal(AdrenalineTriggerType.Audio_HeardCue, adrenalineFromAudioOnly);

        var adrenalineFromVisual = MicroMoveEngine.EvaluateVisualVsAudioAdrenalinePure(
            isEnemyVisible: false,
            hasConfirmedVisualContact: true,
            hasRecentSectorAudio: false,
            hasNearbyCombatAllyAudio: false,
            hasActiveHotzone: false);
        Assert.Equal(AdrenalineTriggerType.Vision_Spotted, adrenalineFromVisual);
    }

    // Item 2: MicroMove/TradeSpacing cedem durante trânsito ativo de TacticalNavigation quando não há ameaça visual
    [Fact]
    public void Item2_TransitAntiStall_SuppressesMicroMoveWithoutVisualThreat_AndResolvesTacticalNavigation()
    {
        // Sem contato visual nem dano recente em trânsito ativo -> MicroMove deve ser suprimido
        Assert.True(MicroMoveEngine.ShouldSuppressMicroMoveDuringTransit(
            isActiveTacticalTransit: true,
            hasConfirmedVisualThreat: false,
            hasRecentCombatDamage: false,
            isYieldCooldownActive: false));

        // Mesmo com dano/ameaça, cooldown de yield ativo suprime MicroMove para destravar o Meio
        Assert.True(MicroMoveEngine.ShouldSuppressMicroMoveDuringTransit(
            isActiveTacticalTransit: true,
            hasConfirmedVisualThreat: true,
            hasRecentCombatDamage: true,
            isYieldCooldownActive: true));

        // Com contato visual confirmado e sem yield cooldown, MicroMove volta a atuar
        Assert.False(MicroMoveEngine.ShouldSuppressMicroMoveDuringTransit(
            isActiveTacticalTransit: true,
            hasConfirmedVisualThreat: true,
            hasRecentCombatDamage: false,
            isYieldCooldownActive: false));

        var arbitrator = new MovementArbitrator();
        int slot = 7;
        for (int i = 0; i < 3; i++)
        {
            int tick = 3000 + i;
            float now = 46.875f + (i * 0.015625f);
            arbitrator.BeginTick(tick, now, 2L);

            Assert.True(arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = slot,
                BotName = "Syfers",
                InternalRoundId = 2L,
                GameTick = tick,
                CurrentTime = now,
                Source = MovementIntentSource.TacticalNavigation,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "TransitTo(mid_top_mid_boxes)",
                ExpiresAtTime = now + 0.15f,
                GoalX = 450f,
                GoalY = -950f,
                GoalZ = -160f,
                Hurry = true
            }));

            var decision = arbitrator.CollectAndResolveIntents(slot, tick, now);
            Assert.NotNull(decision);
            Assert.Equal(MovementIntentSource.TacticalNavigation, decision!.WinningIntent.Source);
            Assert.Equal(MovementCommandKind.NavigateNavMesh, decision.WinningIntent.Kind);
            Assert.False(decision.WinningIntent.IsStopping);
            Assert.True(arbitrator.ApplyWinningIntent(decision, controller: null, api: null));
        }
    }

    // Item 4: Defuse lock com histerese (44u enter / 64u exit), IN_USE|IN_DUCK, FilterDefuseLockButtons e isAuthorizedHold
    [Fact]
    public void Item4_DefuseLock_HysteresisArbitrationAndStandstillExemption()
    {
        // > 44u (ex: 50u, caso Round 12): fase de aproximação (NavigateNavMesh sem IN_USE) até colar na C4
        var approach = BotLocomotionDriver.EvaluateDefuseObjectiveCommand(
            curX: 50f, curY: 0f, curZ: 0f,
            bombX: 0f, bombY: 0f, bombZ: 0f,
            isAlreadyLocked: false, isEngineDefusing: false, shouldInjectDefuseInput: true);
        Assert.False(approach.ShouldLockDefuse);
        Assert.Equal(MovementCommandKind.NavigateNavMesh, approach.Kind);
        Assert.False(approach.IsStopping);
        Assert.Equal(0UL, approach.Buttons);

        // <= 44u: entra em defuse lock (NavigateNavMesh + IsStopping=false + IN_USE(32) somente — provado em DIAG_MATRIX CS2!)
        var lockEnter = BotLocomotionDriver.EvaluateDefuseObjectiveCommand(
            curX: 38f, curY: 0f, curZ: 0f,
            bombX: 0f, bombY: 0f, bombZ: 0f,
            isAlreadyLocked: false, isEngineDefusing: false, shouldInjectDefuseInput: true);
        Assert.True(lockEnter.ShouldLockDefuse);
        Assert.Equal(MovementCommandKind.NavigateNavMesh, lockEnter.Kind);
        Assert.False(lockEnter.IsStopping);
        Assert.Equal(BotLocomotionDriver.IN_USE, lockEnter.Buttons);
        Assert.False(lockEnter.ClearLookIfClose);

        // Histerese entre 44u e 64u (ex: 56u): já travado mantém lock estável sem IsStopping nem IN_DUCK
        var lockHoldHysteresis = BotLocomotionDriver.EvaluateDefuseObjectiveCommand(
            curX: 56f, curY: 0f, curZ: 0f,
            bombX: 0f, bombY: 0f, bombZ: 0f,
            isAlreadyLocked: true, isEngineDefusing: false, shouldInjectDefuseInput: true);
        Assert.True(lockHoldHysteresis.ShouldLockDefuse);
        Assert.Equal(MovementCommandKind.NavigateNavMesh, lockHoldHysteresis.Kind);
        Assert.False(lockHoldHysteresis.IsStopping);
        Assert.Equal(BotLocomotionDriver.IN_USE, lockHoldHysteresis.Buttons);

        // FilterDefuseLockButtons preserva IN_USE (e opcionalmente IN_DUCK) e remove IN_JUMP/IN_FORWARD
        ulong dirtyButtons = BotLocomotionDriver.IN_USE | BotLocomotionDriver.IN_JUMP | BotLocomotionDriver.IN_FORWARD | BotLocomotionDriver.IN_DUCK;
        Assert.Equal(BotLocomotionDriver.IN_USE, MovementArbitrator.FilterDefuseLockButtons(dirtyButtons, allowStableCrouch: false));
        Assert.Equal(BotLocomotionDriver.IN_USE | BotLocomotionDriver.IN_DUCK, MovementArbitrator.FilterDefuseLockButtons(dirtyButtons, allowStableCrouch: true));

        // Arbitrador preserva BombObjective NavigateNavMesh + IsStopping=false + IN_USE (32)
        var arbitrator = new MovementArbitrator();
        arbitrator.BeginTick(4100, 64.0625f, 3L);
        arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = 4,
            BotName = "McCoy",
            InternalRoundId = 3L,
            GameTick = 4100,
            CurrentTime = 64.0625f,
            Source = MovementIntentSource.BombObjective,
            Kind = MovementCommandKind.NavigateNavMesh,
            Reason = "CT_DefuseObjective",
            ExpiresAtTime = 64.3125f,
            IsStopping = false,
            IsHoldAuthorized = true,
            ExpectedMovement = false,
            UseUsercmdVelocity = false,
            Buttons = BotLocomotionDriver.IN_USE,
            ButtonsDurationMs = 300
        });
        var decision = arbitrator.CollectAndResolveIntents(4, 4100, 64.0625f);
        Assert.NotNull(decision);
        Assert.Equal(MovementIntentSource.BombObjective, decision!.WinningIntent.Source);
        Assert.False(decision.WinningIntent.IsStopping);
        Assert.True(decision.WinningIntent.IsHoldAuthorized);
        Assert.Equal(BotLocomotionDriver.IN_USE, decision.WinningIntent.Buttons);

        // Watchdog anti -60° Pitch NÃO deve disparar durante defuse ou plant (evita arrancar mira da C4 e disparar Abortdefuse!)
        Assert.False(BotLocomotionDriver.ShouldRunBadPitchWatchdog(
            isGrenadeWeapon: false, isEnemyVisible: false, isDefusingOrDefuseLocked: true, isPlantingC4: false, pitchDeg: 65f));
        Assert.False(BotLocomotionDriver.ShouldRunBadPitchWatchdog(
            isGrenadeWeapon: false, isEnemyVisible: false, isDefusingOrDefuseLocked: false, isPlantingC4: true, pitchDeg: 65f));
        Assert.True(BotLocomotionDriver.ShouldRunBadPitchWatchdog(
            isGrenadeWeapon: false, isEnemyVisible: false, isDefusingOrDefuseLocked: false, isPlantingC4: false, pitchDeg: 65f));

        // MatchTelemetryLogger reconhece defuse / BombObjective como hold autorizado (sem STANDSTILL_LIMIT_EXCEEDED)
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            stance: "AGGRESSIVE_POKE",
            isHoldingSpotWithRemaining: false,
            latestOutcome: null,
            isDefusing: true,
            winningSource: MovementIntentSource.BombObjective,
            winningIsHoldAuthorized: true));
    }

    // Item 5: NotifyCombatDamage(slot, float?, float?, float?, float) aceita coordenadas válidas e nulas sem colidir com (0,0,0)
    [Fact]
    public void Item5_NotifyCombatDamage_HandlesValidAndNullAttackerCoordsForSaveTurn()
    {
        var mapMgr = LoadMirageProfile();
        var driver = new BotLocomotionDriver { MapProfileManager = mapMgr };
        driver.NotifyBombState(isPlanted: false, bombPosition: new Vector(-1160f, -2450f, -168f), isSaveActive: true);

        driver.NotifyCombatDamage(slot: 3, attackerX: -1400f, attackerY: -900f, attackerZ: -168f, currentTime: 80.5f);
        Assert.True(driver.HasRecentCombatDamageForSlot(3, 81.0f));
        Assert.True(driver.TryGetRecentCombatAttackerCoords(3, 81.0f, out float ax, out float ay, out float az));
        Assert.Equal(-1400f, ax, 1);
        Assert.Equal(-900f, ay, 1);
        Assert.Equal(-168f, az, 1);

        // Coordenadas nulas não podem colidir com (0,0,0)
        driver.NotifyCombatDamage(slot: 4, attackerX: null, attackerY: null, attackerZ: null, currentTime: 80.5f);
        Assert.True(driver.HasRecentCombatDamageForSlot(4, 81.0f));
        Assert.False(driver.TryGetRecentCombatAttackerCoords(4, 81.0f, out _, out _, out _));

        // Janela expira após 2.5s
        Assert.False(driver.HasRecentCombatDamageForSlot(3, 84.0f));

        // Item 5 (SpotHold fora de Save): tiro nas costas sem inimigo visível quebra SpotHold e força giro
        Assert.True(BotLocomotionDriver.ShouldBreakSpotHoldOnBackstab(isEnemyVisible: false, hasRecentCombatDamage: true));
        Assert.False(BotLocomotionDriver.ShouldBreakSpotHoldOnBackstab(isEnemyVisible: true, hasRecentCombatDamage: true));
        Assert.False(BotLocomotionDriver.ShouldBreakSpotHoldOnBackstab(isEnemyVisible: false, hasRecentCombatDamage: false));
    }

    // Item 6: FAST_CONTACT (TR_EXEC_B_APARTMENTS_RUSH) passa pelo StagingSpotId em Apartamentos B antes do ExecuteSpotId
    [Fact]
    public void Item6_FastContactRush_RoutesThroughStagingCorridorBeforeExecute()
    {
        var mapMgr = LoadMirageProfile();
        var catalog = new MirageTacticalCatalog().TrTactics;
        var bRush = catalog.FirstOrDefault(t => t.TacticId == "TR_EXEC_B_APARTMENTS_RUSH");

        Assert.NotNull(bRush);
        Assert.Equal(RoundTempo.FAST_CONTACT, bRush!.Tempo);
        Assert.True(bRush.Orders.Count >= 5);

        foreach (var order in bRush.Orders)
        {
            Assert.False(string.IsNullOrWhiteSpace(order.StagingSpotId));
            Assert.False(string.IsNullOrWhiteSpace(order.ExecuteSpotId));
            Assert.NotEqual(order.StagingSpotId, order.ExecuteSpotId);

            var stagingSpot = mapMgr.GetSpotById(order.StagingSpotId);
            var execSpot = mapMgr.GetSpotById(order.ExecuteSpotId);
            Assert.NotNull(stagingSpot);
            Assert.NotNull(execSpot);
        }

        // No T Spawn (longe de StagingSpotId), FAST_CONTACT DEVE navegar para Staging primeiro
        var entryOrder = bRush.Orders.First(o => o.RoleKey == "EntryFragger");
        var entryStaging = mapMgr.GetSpotById(entryOrder.StagingSpotId)!;
        var entryExec = mapMgr.GetSpotById(entryOrder.ExecuteSpotId)!;

        var step1 = PacingAndFallbackController.EvaluateFastContactCorridorProgression(
            botX: 1100f, botY: 300f, // T Spawn
            stagingX: entryStaging.X, stagingY: entryStaging.Y,
            execX: entryExec.X, execY: entryExec.Y,
            alreadyReachedStaging: false,
            elapsedSeconds: 0.5f,
            safetyTimeoutSeconds: 8.0f);
        Assert.Equal(PacingAndFallbackController.FastContactCorridorAction.NavigateToStaging, step1);

        // Ao atingir o corredor de Staging (<= 140u), avança imediatamente para Execute
        var step2 = PacingAndFallbackController.EvaluateFastContactCorridorProgression(
            botX: entryStaging.X + 40f, botY: entryStaging.Y - 30f,
            stagingX: entryStaging.X, stagingY: entryStaging.Y,
            execX: entryExec.X, execY: entryExec.Y,
            alreadyReachedStaging: false,
            elapsedSeconds: 4.0f,
            safetyTimeoutSeconds: 8.0f);
        Assert.Equal(PacingAndFallbackController.FastContactCorridorAction.AdvanceToExecute, step2);

        // Contrato explícito PacingAndFallbackController.UpdateTick(float currentTime)
        var pacing = new PacingAndFallbackController(null!, mapMgr, new RoleManager(), new BotLocomotionDriver { MapProfileManager = mapMgr });
        pacing.UpdateTick(15.0f);
    }

    // Item 8: PacingAndFallbackController não deve emitir spam de tática/ritmo no chat in-game
    [Fact]
    public void Item8_PacingAndFallbackController_EmitsZeroTacticPaceChatBroadcasts()
    {
        string repoRoot = FindRepoRoot();
        string pacingPath = Path.Combine(repoRoot, "src", "CsBotManager", "PacingAndFallbackController.cs");
        Assert.True(File.Exists(pacingPath), $"Missing {pacingPath}");

        string source = File.ReadAllText(pacingPath);
        Assert.DoesNotContain("PrintTeamChat(", source);
        Assert.DoesNotContain("PrintToChat(", source);
        Assert.DoesNotContain("PrintToChatAll(", source);
    }
}
