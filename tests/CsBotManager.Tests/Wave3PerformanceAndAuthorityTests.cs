using System;
using System.IO;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class Wave3PerformanceAndAuthorityTests
{
    private static string FindMirageNavGraphPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("de_mirage_nav_graph.json não encontrado.");
    }

    // ==================== PERF-02 ====================

    [Fact]
    public void Perf02_NavMeshGraph_DirectedEdgeCache_MatchesExactPortalWidthsAndTraversability()
    {
        string path = FindMirageNavGraphPath();
        var graph = NavMeshGraph.LoadFromFile(path);
        Assert.True(graph.AreaCount > 2000);

        int checkedEdges = 0;
        foreach (int u in graph.AreaIds)
        {
            if (!graph.TryGetAreaView(u, out var view)) continue;
            foreach (int v in view.Connections)
            {
                var rFalse = graph.EvaluateDirectedEdgeTraversability(u, v, allowExplicitSpecialTransition: false);
                var rTrue = graph.EvaluateDirectedEdgeTraversability(u, v, allowExplicitSpecialTransition: true);
                double w = graph.GetPortalWidth(u, v);

                Assert.Equal(rFalse.PortalWidthUnits, rTrue.PortalWidthUnits);
                Assert.Equal(w, rFalse.PortalWidthUnits);
                Assert.Equal(rFalse.Traversable, graph.IsTraversableDirectedEdge(u, v, false));
                Assert.Equal(rTrue.Traversable, graph.IsTraversableDirectedEdge(u, v, true));
                if (rFalse.Traversable)
                {
                    Assert.True(rTrue.Traversable);
                }
                checkedEdges++;
            }
        }
        Assert.True(checkedEdges > 5000, $"Esperava >5000 arestas dirigidas, obteve {checkedEdges}");

        // Área inexistente preserva InvalidAreaMissing
        var missing = graph.EvaluateDirectedEdgeTraversability(-999, -888, false);
        Assert.Equal(DirectedEdgeTraversabilityStatus.InvalidAreaMissing, missing.Status);
        Assert.False(missing.Traversable);
    }

    [Fact]
    public void Perf02_MovementArbitrator_StableSort_HysteresisSuppressedCount_AndNoAliasing()
    {
        var arb = new MovementArbitrator();
        arb.BeginTick(100, 10.0f, 1);

        // Dois intents de mesma Source e mesmo GameTick: ordem relativa em empate deve ser estável (first in wins)
        var i1 = new MovementIntent
        {
            BotSlot = 3, BotName = "Bot3", GameTick = 100, CurrentTime = 10.0f, InternalRoundId = 1,
            Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh,
            Reason = "FirstNav", ExpiresAtTime = 10.5f, GoalX = 10, GoalY = 20, GoalZ = 0
        };
        var i2 = new MovementIntent
        {
            BotSlot = 3, BotName = "Bot3", GameTick = 100, CurrentTime = 10.0f, InternalRoundId = 1,
            Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh,
            Reason = "SecondNav", ExpiresAtTime = 10.5f, GoalX = 30, GoalY = 40, GoalZ = 0
        };
        var i3 = new MovementIntent
        {
            BotSlot = 3, BotName = "Bot3", GameTick = 100, CurrentTime = 10.0f, InternalRoundId = 1,
            Source = MovementIntentSource.MicroMove, Kind = MovementCommandKind.UsercmdVector,
            Reason = "Micro", ExpiresAtTime = 10.5f, UseUsercmdVelocity = true, ForwardMove = 100
        };

        Assert.True(arb.PublishDuringCollection(i3, 100, 1));
        Assert.True(arb.PublishDuringCollection(i1, 100, 1));
        Assert.True(arb.PublishDuringCollection(i2, 100, 1));

        var dec100 = arb.CollectAndResolveIntents(3, 100, 10.0f);
        Assert.NotNull(dec100);
        Assert.Equal("Micro", dec100!.WinningIntent.Reason);
        // MicroMove preservou Goal macro de FirstNav (estabilidade!)
        Assert.Equal(10f, dec100.WinningIntent.GoalX);
        Assert.Equal(2, dec100.SuppressedIntents.Count);
        Assert.Equal("FirstNav", dec100.SuppressedIntents[0].Reason);
        Assert.Equal("SecondNav", dec100.SuppressedIntents[1].Reason);

        var snap = arb.GetAuditSnapshot();
        Assert.True(snap.SuppressedPairs.ContainsKey("TacticalNavigation_suppressed_by_MicroMove"));
        Assert.Equal(2, snap.SuppressedPairs["TacticalNavigation_suppressed_by_MicroMove"]);

        // Próximo tick dentro da janela de histerese com apenas TacticalNavigation -> prevWinner (MicroMove) vence e TODOS os candidatos são suprimidos
        arb.BeginTick(101, 10.016f, 1);
        var i4 = new MovementIntent
        {
            BotSlot = 3, BotName = "Bot3", GameTick = 101, CurrentTime = 10.016f, InternalRoundId = 1,
            Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh,
            Reason = "OnlyNav101", ExpiresAtTime = 10.5f, GoalX = 50, GoalY = 60, GoalZ = 0
        };
        Assert.True(arb.PublishDuringCollection(i4, 101, 1));
        var dec101 = arb.CollectAndResolveIntents(3, 101, 10.016f);
        Assert.NotNull(dec101);
        Assert.True(dec101!.HysteresisPreservedPreviousWinner);
        Assert.Equal("Micro", dec101.WinningIntent.Reason);
        Assert.Single(dec101.SuppressedIntents);
        Assert.Equal("OnlyNav101", dec101.SuppressedIntents[0].Reason);
        // Zero aliasing com dec100
        Assert.Equal(2, dec100.SuppressedIntents.Count);

        // ResetRound limpa tudo sem erro
        arb.ResetRound(null);
        Assert.Null(arb.GetLastDecision(3));
    }

    // ==================== AUTH-02 ====================

    [Fact]
    public void Auth02_AntiFlashLookOverride_AndSanitization_RespectSafetyBoundaries()
    {
        var arb = new MovementArbitrator();
        arb.SetAntiFlashLookOverride(5, 100f, 200f, -150f, expiresAt: 12.0f, throwerSlot: 2, taskId: "utask_test");

        Assert.True(arb.HasActiveAntiFlashLook(5, 10.5f));
        Assert.False(arb.HasActiveAntiFlashLook(5, 12.5f)); // expirado

        // Sanitização limita pitch extremo em desnível próximo
        bool ok = MovementArbitrator.TrySanitizeLookAtTarget(100f, 100f, 999f, 100f, 80f, 0f, isEnemyVisible: false, out _, out _, out float safeZ);
        Assert.True(ok);
        Assert.True(safeZ < 120f);

        // Com inimigo visível, nunca sanitiza/sobrescreve look
        Assert.False(MovementArbitrator.TrySanitizeLookAtTarget(200f, 200f, 50f, 100f, 100f, 0f, isEnemyVisible: true, out _, out _, out _));

        // ClearAntiFlashLookByTask remove corretamente
        arb.SetAntiFlashLookOverride(5, 100f, 200f, -150f, expiresAt: 15.0f, throwerSlot: 2, taskId: "utask_abc");
        arb.ClearAntiFlashLookByTask("utask_abc");
        Assert.False(arb.HasActiveAntiFlashLook(5, 10.5f));
    }

    // ==================== AUTH-03 ====================

    [Fact]
    public void Auth03_WeaponAuthorityGate_ReadOnlyQueryDoesNotSuppress_AndHistoryIsBounded()
    {
        var lease = new PositioningV4WeaponAuthorityLease();
        lease.AcquireForPair(1, 2, tick: 10);

        // Query pura NÃO incrementa SuppressedCompetingWritesCount nem polui _suppressed
        Assert.False(lease.CanExternalWriterModify(1, isCombatEmergency: false));
        Assert.True(lease.CanExternalWriterModify(1, isCombatEmergency: true));
        Assert.True(lease.CanExternalWriterModify(7, isCombatEmergency: false));
        Assert.Equal(0, lease.SuppressedCompetingWritesCount);
        Assert.Empty(lease.SuppressedWrites);

        // TryAuthorizeExternalWriter preserva contagem exata mesmo após MaxSuppressedHistory
        int totalCalls = PositioningV4WeaponAuthorityLease.MaxSuppressedHistory + 100;
        for (int i = 0; i < totalCalls; i++)
        {
            Assert.False(lease.TryAuthorizeExternalWriter(1, "WRITER_TEST", isCombatEmergency: false, tick: 20 + i));
        }
        Assert.Equal(totalCalls, lease.SuppressedCompetingWritesCount);
        Assert.Equal(PositioningV4WeaponAuthorityLease.MaxSuppressedHistory, lease.SuppressedWrites.Count);

        // BotWeaponAuthorityGate separa query pura de escrita real
        var gate = new BotWeaponAuthorityGate
        {
            CanTrV4ExternalWrite = (s, e) => lease.CanExternalWriterModify(s, e),
            TryAuthorizeV4ExternalWrite = (s, w, e) => lease.TryAuthorizeExternalWriter(s, w, e, 999)
        };
        Assert.False(gate.CanExternalWriterModify(1, "WATCHDOG", false));
        Assert.Equal(totalCalls, lease.SuppressedCompetingWritesCount); // inalterado!
        Assert.True(gate.TryAuthorizeWrite(1, "COMBAT_SWAP", true));
        var snap = gate.GetAuditSnapshot();
        Assert.Equal(1, snap.ReadOnlyQueriesTotal);
        Assert.Equal(1, snap.CombatEmergenciesAuthorized);
        Assert.Equal(0, snap.WriteAttemptsSuppressed);
    }

    // ==================== AUTH-05 ====================

    [Fact]
    public void Auth05_SlotOwnershipLeaseView_DetectsDoubleOwnershipAndPrecedence()
    {
        var view = new SlotOwnershipLeaseView();

        var single = view.EvaluateOwnership(
            slot: 4, isBombDefuseOrPlantLocked: false, isUtilityThrowActive: false,
            isV4TrOwned: false, isV4CtOwned: true, isOpeningCanaryOwned: false, isUtilityTaskActive: false);
        Assert.False(single.HasDoubleOwnership);
        Assert.Equal(SlotOwnerKind.PositioningV4Ct, single.EffectiveOwner);
        Assert.Equal(0, view.OwnershipConflictsDetected);

        var dbl = view.EvaluateOwnership(
            slot: 4, isBombDefuseOrPlantLocked: false, isUtilityThrowActive: false,
            isV4TrOwned: true, isV4CtOwned: true, isOpeningCanaryOwned: false, isUtilityTaskActive: false);
        Assert.True(dbl.HasDoubleOwnership);
        Assert.Equal(2, dbl.ExclusiveOwnerCount);
        Assert.Equal(1, view.OwnershipConflictsDetected);

        // Precedência: BombObjective > UtilityThrow > V4 > UtilityTask > LegacyNav
        var bomb = view.EvaluateOwnership(
            slot: 4, isBombDefuseOrPlantLocked: true, isUtilityThrowActive: true,
            isV4TrOwned: true, isV4CtOwned: false, isOpeningCanaryOwned: false, isUtilityTaskActive: true);
        Assert.Equal(SlotOwnerKind.BombObjective, bomb.EffectiveOwner);
        Assert.False(bomb.HasDoubleOwnership);
    }

    [Fact]
    public void Auth05_TryCommitFreezePlan_RejectsWhenExternalOwnerCheckReturnsFalse()
    {
        var trFlags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true
        };
        var trCoord = new PositioningV4AtomicExecutionCoordinator(trFlags);
        var phaseOpen = new PositioningV4PhaseRoute("OPENING_TRANSIT", "OPENING", "h1", Array.Empty<int>(), Array.Empty<PositioningV4Waypoint>(), 0, 100, 120, 500);
        var phaseStg = new PositioningV4PhaseRoute("STAGING", "STG", "h2", Array.Empty<int>(), Array.Empty<PositioningV4Waypoint>(), 0, 100, 120, 500);
        var phaseFin = new PositioningV4PhaseRoute("FINAL", "FIN", "h3", Array.Empty<int>(), Array.Empty<PositioningV4Waypoint>(), 0, 100, 120, 500);
        var routeA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.A, "reg_a", false, Array.Empty<string>(), 1000, 1.0, phaseOpen, phaseStg, phaseFin, 500, 600, 1000);
        var routeB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.A, "reg_b", false, Array.Empty<string>(), 1000, 1.0, phaseOpen, phaseStg, phaseFin, 500, 600, 1000);
        var sync = new SynchronizationSchedule(true, "", 0, 0, 0, 0, 500, 1000);
        var plan = new PositioningV4TeamPlan("p1", "ph1", "pair1", "snap1", 1, "A", "A_EXEC", 1, "SUPPORT", routeA, 2, "LURK", routeB, sync);

        Assert.False(trCoord.TryCommitFreezePlan(plan, 10, externalOwnerCheck: slot => slot != 2));
        Assert.False(trCoord.IsActive);
        Assert.Equal(0, trCoord.WeaponAuthority.ActiveLeaseCount);
    }

    [Fact]
    public void Auth02_CounterStrafe_InheritsImmediateThreatLookOnly_WithoutLosingStopOrHold()
    {
        var arb = new MovementArbitrator();
        arb.BeginTick(200, 20.0f, 1);

        var cs = new MovementIntent
        {
            BotSlot = 4, BotName = "Bot4", GameTick = 200, CurrentTime = 20.0f, InternalRoundId = 1,
            Source = MovementIntentSource.CounterStrafe, Kind = MovementCommandKind.HoldStop,
            Reason = "WeaponBrake(Rifle:215u/s)", ExpiresAtTime = 20.08f,
            UseUsercmdVelocity = true, ForwardMove = -150f, SideMove = 0f,
            IsStopping = true, IsHoldAuthorized = true, ExpectedMovement = false, WaitDurationSeconds = 0.08f
        };
        var lookOnly = new MovementIntent
        {
            BotSlot = 4, BotName = "Bot4", GameTick = 200, CurrentTime = 20.0f, InternalRoundId = 1,
            Source = MovementIntentSource.EmergencyFallback, Kind = MovementCommandKind.NavigateNavMesh,
            Scope = MovementScope.LocalMicroMove,
            Reason = "ImmediateThreatLookOnly", ExpiresAtTime = 20.04f,
            IsStopping = true, IsHoldAuthorized = true, WaitDurationSeconds = 0.12f,
            LookX = 120f, LookY = -340f, LookZ = -100f, LookDuration = 0.45f, LookTolerance = 6.0f, ClearLookIfClose = false
        };

        Assert.True(arb.PublishDuringCollection(cs, 200, 1));
        Assert.True(arb.PublishDuringCollection(lookOnly, 200, 1));

        var dec = arb.CollectAndResolveIntents(4, 200, 20.0f);
        Assert.NotNull(dec);
        Assert.Equal(MovementIntentSource.CounterStrafe, dec!.WinningIntent.Source);
        Assert.True(dec.WinningIntent.IsStopping);
        Assert.Equal(-150f, dec.WinningIntent.ForwardMove);
        Assert.Equal(120f, dec.WinningIntent.LookX);
        Assert.Equal(-340f, dec.WinningIntent.LookY);
        Assert.Equal(-100f, dec.WinningIntent.LookZ);

        // Sem CounterStrafe: ImmediateThreatLookOnly preserva LocalMicroMove e IsStopping (hold legítimo).
        arb.BeginTick(201, 20.016f, 1);
        var solo = new MovementIntent
        {
            BotSlot = 6, BotName = "Bot6", GameTick = 201, CurrentTime = 20.016f, InternalRoundId = 1,
            Source = MovementIntentSource.EmergencyFallback, Kind = MovementCommandKind.NavigateNavMesh,
            Scope = MovementScope.LocalMicroMove,
            Reason = "ImmediateThreatLookOnly", ExpiresAtTime = 20.056f,
            IsStopping = true, IsHoldAuthorized = true, WaitDurationSeconds = 0.12f,
            LookX = 10f, LookY = 20f, LookZ = 30f
        };
        Assert.True(arb.PublishDuringCollection(solo, 201, 1));
        var decSolo = arb.CollectAndResolveIntents(6, 201, 20.016f);
        Assert.NotNull(decSolo);
        Assert.Equal(MovementScope.LocalMicroMove, decSolo!.WinningIntent.Scope);
        Assert.True(decSolo.WinningIntent.IsStopping);
    }

    [Fact]
    public void Auth03_MobilityBrake_NonEmergencyBlockedByV4AndUtilityLock_EmergencyAllowed()
    {
        var lease = new PositioningV4WeaponAuthorityLease();
        lease.AcquireForPair(3, 4, tick: 50);
        bool utilityLocked = false;

        var gate = new BotWeaponAuthorityGate
        {
            CanTrV4ExternalWrite = (s, e) => lease.CanExternalWriterModify(s, e),
            TryAuthorizeV4ExternalWrite = (s, w, e) => lease.TryAuthorizeExternalWriter(s, w, e, 51),
            IsUtilityThrowOrBrakeLocked = s => utilityLocked && s == 7
        };

        // Não-emergencial em slot sob lease V4 -> bloqueado
        Assert.False(gate.CanExternalWriterModify(3, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: false));
        Assert.False(gate.TryAuthorizeWrite(3, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: false));

        // Não-emergencial em slot com UtilityThrow ativo -> bloqueado
        utilityLocked = true;
        Assert.False(gate.CanExternalWriterModify(7, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: false));
        Assert.False(gate.TryAuthorizeWrite(7, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: false));

        // Emergência real de combate -> sempre autorizada em ambos
        Assert.True(gate.CanExternalWriterModify(3, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: true));
        Assert.True(gate.TryAuthorizeWrite(3, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: true));
        Assert.True(gate.TryAuthorizeWrite(7, "MOBILITY_CONTROLLER_BRAKE", isCombatEmergency: true));

        var snap = gate.GetAuditSnapshot();
        Assert.Equal(2, snap.WriteAttemptsSuppressed);
        Assert.Equal(2, snap.CombatEmergenciesAuthorized);
        Assert.Equal(2, snap.SuppressedByWriter["MOBILITY_CONTROLLER_BRAKE"]);
    }
}
