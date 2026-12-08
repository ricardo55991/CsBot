using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtLocalEdgeState
{
    EDGE_APPROACH,
    EDGE_ALIGNMENT,
    EDGE_ENTRY,
    EDGE_CROSSING,
    EDGE_EXIT,
    EDGE_CONFIRMED,
    EDGE_FAILED,
}

/// <summary>
/// Identidade única de uma instância de travessia de aresta perfilada (Stage 2-R2.1 Fase B).
/// </summary>
public sealed record CtProfiledEdgeTraversalStep(
    string PlanHash,
    string RouteHash,
    int Slot,
    CtEdgeProfileKey ProfileKey,
    int SourceArea,
    int DestinationArea,
    int RouteStepIndex,
    int TraversalGeneration);

public sealed class CtSlotEdgeTraversalState
{
    public int Slot { get; init; }
    public string PlanHash { get; init; } = string.Empty;
    public string RouteHash { get; init; } = string.Empty;
    public int WaypointIndex { get; set; }
    public int LastConfirmedWaypointIndex { get; set; } = -1;
    public int TraversalGeneration { get; set; }
    public CtLocalEdgeState EdgeState { get; set; } = CtLocalEdgeState.EDGE_APPROACH;
    public CtProfiledEdgeTraversalStep? ActiveStep { get; set; }
    public HashSet<int> ConsumedProfileStepIndices { get; } = new();
    public HashSet<int> ActivatedProfileStepIndices { get; } = new();
    public int EdgeEnteredTick { get; set; }
    public int LowSpeedTicksOnEdge { get; set; }
    public int LocalRecoveryStep { get; set; }
    public double LastSignedDist { get; set; } = double.NegativeInfinity;
    public double MaxSignedDistObserved { get; set; } = double.NegativeInfinity;
    public double LastLateralOffset { get; set; }
    public bool UsingAlternativeRoute { get; set; }
    public string ConfirmationStage { get; set; } = "NONE";
    // Estado mínimo local para PortalChain (Gate 3A.4 / 3A.5)
    public CtPortalChainFsmState PortalChainState { get; set; } = CtPortalChainFsmState.APPROACH_ENTRY;
    public int RecoveryStepEnteredTick { get; set; } = -1;
    public int HighestChainSeqIndexObserved { get; set; } = -1;
    public bool PortalPlaneCrossed { get; set; }
    public int OffChainAreaSwitches { get; set; }
    public int LastObservedNavArea { get; set; } = -1;
    public int SteeringSignFlips { get; set; }
    public double LastSteeringDot { get; set; }
    public Queue<(int Tick, double SignedProgress, double AnchorDist)> ProgressWindow { get; } = new();
    public string LastFailureCategory { get; set; } = "NONE";
    // Gate 3A-R1 (Defeito Crítico #2): memória explícita de desvio off-chain pendente (default-deny)
    public bool PendingOffChainDeviation { get; set; }
}

public sealed record CtLocalEdgeStepDecision(
    CtRouteWaypoint SteeringTarget,
    CtLocalEdgeState EdgeState,
    bool IsProfiledEdge,
    bool UseInternalNavSteerFallback,
    double SignedPortalDist,
    double LateralOffset,
    int LocalRecoveryStep,
    bool TriggeredAlternativeRoute,
    bool EdgeFailed,
    string Reason);

/// <summary>
/// Controlador local de travessia de aresta e recovery local (Stage 2-R2.1).
/// Cada aresta perfilada é uma única instância CtProfiledEdgeTraversalStep consumida exatamente uma vez.
/// Garante profile_reentry_after_confirm = 0, profile_duplicate_activation = 0,
/// edge_step_double_advance = 0 e stale_profile_instance = 0.
/// </summary>
public sealed class PositioningV4CtLocalEdgeTraversalController
{
    public const double DirectWaypointAdvanceRadius2D = 44.0;
    public const int LowSpeedStallThresholdTicks = 28; // ~0.44s @ 64Hz
    public const int MaxLocalRecoverySteps = 7;

    private readonly Dictionary<int, CtSlotEdgeTraversalState> _statesBySlot = new();

    public int EdgeProfileActivations { get; private set; }
    public int DirectEdgeActivations { get; private set; }
    public int AlternativeRouteActivations { get; private set; }
    public int LocalRecoveryAttempts { get; private set; }
    public int LocalRecoverySuccesses { get; private set; }
    public int EdgeFailures { get; private set; }
    public int EdgeStateResets { get; private set; }
    public int DoubleAdvanceViolations { get; private set; }
    public int RemainingDeadlineRejections { get; private set; }
    public int ProfileReentryAfterConfirmCount { get; private set; }
    public int ProfileDuplicateActivationCount { get; private set; }
    public int StaleProfileInstanceCount { get; private set; }
    public int FalseTraversalConfirmations { get; private set; }
    public int ExitCorridorConfirmations { get; private set; }
    public int BacktrackRejections { get; private set; }
    public int MarketEntry1557Activations { get; private set; }
    public int PortalChainActivations { get; private set; }
    public int PortalChainConfirmations { get; private set; }
    public int PortalChainFailures { get; private set; }
    public int HighSpeedOscillationDetections { get; private set; }
    public int TopologicalDeviationDetections { get; private set; }
    public int PersistentRecoveryTicksTotal { get; private set; }
    public int LegacySupersededRejections { get; private set; }
    public int OffChainBypassBlocks { get; private set; }
    public int OffChainReentryResets { get; private set; }

    public CtSlotEdgeTraversalState? GetSlotState(int slot) =>
        _statesBySlot.TryGetValue(slot, out var s) ? s : null;

    public void ResetSlot(int slot, string reason)
    {
        if (_statesBySlot.Remove(slot))
            EdgeStateResets++;
    }

    public void ResetAll(string reason)
    {
        if (_statesBySlot.Count > 0)
        {
            EdgeStateResets += _statesBySlot.Count;
            _statesBySlot.Clear();
        }
    }

    public CtLocalEdgeStepDecision EvaluateStep(
        int slot,
        string planHash,
        CtCertifiedPhaseRoute activeRoute,
        CtCertifiedPhaseRoute? alternativeRoute,
        PositioningV4CtEdgeProfileRegistry registry,
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        int tick,
        double curX, double curY, double curZ,
        int currentNavAreaId,
        double speed2D,
        double remainingDeadlineSeconds,
        ref int waypointIndex)
    {
        if (activeRoute.Waypoints.Length == 0)
            throw new InvalidOperationException("CT_ROUTE_HAS_NO_WAYPOINTS");

        if (!_statesBySlot.TryGetValue(slot, out var st) ||
            !string.Equals(st.PlanHash, planHash, StringComparison.Ordinal) ||
            !string.Equals(st.RouteHash, activeRoute.CtPhaseRouteHash, StringComparison.Ordinal))
        {
            int nextGen = (st?.TraversalGeneration ?? 0) + 1;
            if (st != null) EdgeStateResets++;
            st = new CtSlotEdgeTraversalState
            {
                Slot = slot,
                PlanHash = planHash,
                RouteHash = activeRoute.CtPhaseRouteHash,
                WaypointIndex = Math.Clamp(waypointIndex, 0, activeRoute.Waypoints.Length - 1),
                TraversalGeneration = nextGen,
                EdgeEnteredTick = tick,
            };
            _statesBySlot[slot] = st;
        }

        // Impedir reentrada em índice já consumido (proteção determinística de geração/índice)
        while (st.ConsumedProfileStepIndices.Contains(st.WaypointIndex) && st.WaypointIndex < activeRoute.Waypoints.Length - 1)
        {
            st.WaypointIndex++;
        }

        waypointIndex = Math.Clamp(st.WaypointIndex, 0, activeRoute.Waypoints.Length - 1);
        var wp = activeRoute.Waypoints[waypointIndex];

        // Gate 3A-R1 (Defeito Crítico #1 - defesa em profundidade no controlador):
        // Rejeitar fail-closed qualquer waypoint com aresta legada 1451->1449, mesmo se injetado artificialmente.
        if (PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(wp.SourceAreaId, wp.AreaId) ||
            (wp.ProfileKey != null && PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(wp.ProfileKey.SourceAreaId, wp.ProfileKey.DestinationAreaId)))
        {
            st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
            st.LastFailureCategory = "LEGACY_SUPERSEDED_EDGE";
            st.ActiveStep = null;
            LegacySupersededRejections++;
            EdgeFailures++;
            return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, 0, 0, st.LocalRecoveryStep, false, true, "LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN");
        }

        PositioningV4CtEdgeTraversalProfile? profile = null;
        PositioningV4CtPortalChainProfile? portalChain = null;
        bool isProfiled = false;
        if (wp.ProfileKey != null)
        {
            if (!wp.ProfileKey.MatchesContext(mapId, navMeshSha256, evidenceDigest))
            {
                ResetSlot(slot, "PROFILE_HASH_MISMATCH");
                EdgeFailures++;
                return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, 0, 0, st.LocalRecoveryStep, false, true, "PROFILE_HASH_MISMATCH");
            }
            if (registry.TryGetPortalChain(mapId, navMeshSha256, evidenceDigest, wp.SourceAreaId, wp.AreaId, out portalChain, out bool pcMismatch) && !pcMismatch && portalChain != null)
            {
                return EvaluatePortalChainStep(
                    st, wp, portalChain, activeRoute, tick, curX, curY,
                    currentNavAreaId, speed2D, ref waypointIndex);
            }
            if (registry.TryGetProfile(mapId, navMeshSha256, evidenceDigest, wp.SourceAreaId, wp.AreaId, out profile, out bool mismatch) && !mismatch && profile != null)
            {
                isProfiled = true;
            }
        }

        if (isProfiled && profile != null)
        {
            return EvaluateSingleProfiledEdgeStep(
                st, wp, profile, activeRoute, alternativeRoute, tick, curX, curY,
                currentNavAreaId, speed2D, remainingDeadlineSeconds, ref waypointIndex);
        }

        // Aresta direta sem perfil especial
        DirectEdgeActivations++;
        double d2 = Math.Sqrt((wp.X - curX) * (wp.X - curX) + (wp.Y - curY) * (wp.Y - curY));
        bool areaReached = currentNavAreaId > 0 && currentNavAreaId == wp.AreaId;

        if (waypointIndex < activeRoute.Waypoints.Length - 1)
        {
            bool confirmed = (d2 <= DirectWaypointAdvanceRadius2D && (currentNavAreaId <= 0 || areaReached)) ||
                             (areaReached && d2 <= 96.0);
            if (confirmed && waypointIndex > st.LastConfirmedWaypointIndex)
            {
                st.LastConfirmedWaypointIndex = waypointIndex;
                waypointIndex++;
                st.WaypointIndex = waypointIndex;
                st.EdgeEnteredTick = tick;
                st.LowSpeedTicksOnEdge = 0;
                st.LocalRecoveryStep = 0;
                wp = activeRoute.Waypoints[waypointIndex];
            }
        }

        return new(wp, CtLocalEdgeState.EDGE_CROSSING, false, true, -d2, 0.0, st.LocalRecoveryStep, false, false, "DIRECT_PORTAL_OK");
    }

    private CtLocalEdgeStepDecision EvaluateSingleProfiledEdgeStep(
        CtSlotEdgeTraversalState st,
        CtRouteWaypoint wp,
        PositioningV4CtEdgeTraversalProfile profile,
        CtCertifiedPhaseRoute activeRoute,
        CtCertifiedPhaseRoute? alternativeRoute,
        int tick,
        double curX, double curY,
        int currentNavAreaId,
        double speed2D,
        double remainingDeadlineSeconds,
        ref int waypointIndex)
    {
        // Ativar instância única identificada pelos 8 campos obrigatórios
        if (st.ActiveStep == null || st.ActiveStep.RouteStepIndex != waypointIndex)
        {
            if (st.ConsumedProfileStepIndices.Contains(waypointIndex))
            {
                ProfileReentryAfterConfirmCount++;
                if (waypointIndex < activeRoute.Waypoints.Length - 1)
                {
                    waypointIndex++;
                    st.WaypointIndex = waypointIndex;
                }
                return new(activeRoute.Waypoints[waypointIndex], CtLocalEdgeState.EDGE_CONFIRMED, true, false, 0, 0, 0, false, false, "SKIP_ALREADY_CONSUMED");
            }
            if (st.ActivatedProfileStepIndices.Contains(waypointIndex))
            {
                ProfileDuplicateActivationCount++;
            }
            else
            {
                st.ActivatedProfileStepIndices.Add(waypointIndex);
                EdgeProfileActivations++;
                if (profile.Key.SourceAreaId == 1557 && profile.Key.DestinationAreaId == 1556)
                    MarketEntry1557Activations++;
            }

            st.ActiveStep = new CtProfiledEdgeTraversalStep(
                PlanHash: st.PlanHash,
                RouteHash: st.RouteHash,
                Slot: st.Slot,
                ProfileKey: profile.Key,
                SourceArea: wp.SourceAreaId,
                DestinationArea: wp.AreaId,
                RouteStepIndex: waypointIndex,
                TraversalGeneration: st.TraversalGeneration);
            st.EdgeState = CtLocalEdgeState.EDGE_APPROACH;
            st.MaxSignedDistObserved = double.NegativeInfinity;
            st.ConfirmationStage = "NONE";
            st.EdgeEnteredTick = tick;
            st.LowSpeedTicksOnEdge = 0;
            st.LocalRecoveryStep = 0;
        }

        double ax = profile.ExitTarget.X - profile.EntryTarget.X;
        double ay = profile.ExitTarget.Y - profile.EntryTarget.Y;
        double alen = Math.Sqrt(ax * ax + ay * ay);
        if (alen < 1e-3) alen = 1.0;
        double nx = ax / alen, ny = ay / alen;
        double tx = -ny, ty = nx;

        double relX = curX - profile.CrossingTarget.X;
        double relY = curY - profile.CrossingTarget.Y;
        double signedDist = relX * nx + relY * ny;
        double lateralOffset = relX * tx + relY * ty;
        double prevSigned = st.LastSignedDist;
        st.LastSignedDist = signedDist;
        if (signedDist > st.MaxSignedDistObserved) st.MaxSignedDistObserved = signedDist;
        st.LastLateralOffset = lateralOffset;

        // Stage 2-R2.2 (Fases B-C): 3 intervalos separados (Entry, Crossing, ExitCorridor) + checagem de backtracking
        bool entryLateralValid = lateralOffset >= profile.AllowedLateralMinU && lateralOffset <= profile.AllowedLateralMaxU;
        bool exitCorridorValid = lateralOffset >= profile.ExitCorridorMinU && lateralOffset <= profile.ExitCorridorMaxU;
        bool isBacktracking = st.MaxSignedDistObserved > 0.0 && (st.MaxSignedDistObserved - signedDist) > profile.MaxAllowedBacktrackU;
        if (isBacktracking) BacktrackRejections++;

        int nextWpAreaId = (waypointIndex + 1 < activeRoute.Waypoints.Length) ? activeRoute.Waypoints[waypointIndex + 1].AreaId : -1;
        bool destOrNextAreaEntered = currentNavAreaId <= 0 || currentNavAreaId == wp.AreaId || (nextWpAreaId > 0 && currentNavAreaId == nextWpAreaId);

        // Estágios cumulativos: PORTAL_PLANE_CROSSED -> DESTINATION_AREA_ENTERED -> EXIT_CORRIDOR_ENTERED -> EXIT_PROGRESS_CONFIRMED -> TRAVERSAL_CONFIRMED
        bool portalPlaneCrossed = signedDist >= profile.MinSignedCrossingU && (double.IsNegativeInfinity(prevSigned) || signedDist >= prevSigned - profile.MaxAllowedBacktrackU);
        bool exitProgressConfirmed = signedDist >= profile.MinLongitudinalExitProgressU && !isBacktracking;

        if (portalPlaneCrossed) st.ConfirmationStage = "PORTAL_PLANE_CROSSED";
        if (portalPlaneCrossed && destOrNextAreaEntered) st.ConfirmationStage = "DESTINATION_AREA_ENTERED";
        if (portalPlaneCrossed && destOrNextAreaEntered && exitCorridorValid) st.ConfirmationStage = "EXIT_CORRIDOR_ENTERED";
        if (portalPlaneCrossed && destOrNextAreaEntered && exitCorridorValid && exitProgressConfirmed) st.ConfirmationStage = "EXIT_PROGRESS_CONFIRMED";

        bool crossingConfirmed = portalPlaneCrossed && destOrNextAreaEntered && exitCorridorValid && exitProgressConfirmed;
        if (crossingConfirmed)
        {
            st.ConfirmationStage = "TRAVERSAL_CONFIRMED";
            ExitCorridorConfirmations++;
            st.EdgeState = CtLocalEdgeState.EDGE_CONFIRMED;
            st.ConsumedProfileStepIndices.Add(waypointIndex);
            st.ActiveStep = null;
            st.LowSpeedTicksOnEdge = 0;
            st.LocalRecoveryStep = 0;
            st.MaxSignedDistObserved = double.NegativeInfinity;

            if (waypointIndex < activeRoute.Waypoints.Length - 1 && waypointIndex > st.LastConfirmedWaypointIndex)
            {
                st.LastConfirmedWaypointIndex = waypointIndex;
                waypointIndex++;
                st.WaypointIndex = waypointIndex;
                st.EdgeEnteredTick = tick;
                return new(activeRoute.Waypoints[waypointIndex], CtLocalEdgeState.EDGE_CONFIRMED, true, false, signedDist, lateralOffset, 0, false, false, "EDGE_CONFIRMED_EXIT_CORRIDOR");
            }
            return new(wp, CtLocalEdgeState.EDGE_CONFIRMED, true, false, signedDist, lateralOffset, 0, false, false, "EDGE_CONFIRMED_FINAL");
        }

        // Detecção de stall local (sem orçamento adicional)
        if (speed2D < 28.0 && (tick - st.EdgeEnteredTick) > 16)
            st.LowSpeedTicksOnEdge++;
        else if (speed2D >= 80.0 && st.LowSpeedTicksOnEdge > 0)
        {
            if (st.LocalRecoveryStep > 0) LocalRecoverySuccesses++;
            st.LowSpeedTicksOnEdge = 0;
        }

        bool localTimeout = profile.LocalTimeoutMs > 0 && ((tick - st.EdgeEnteredTick) * (1000.0 / 64.0)) > profile.LocalTimeoutMs;
        if (st.LowSpeedTicksOnEdge >= LowSpeedStallThresholdTicks || localTimeout)
        {
            st.LocalRecoveryStep++;
            LocalRecoveryAttempts++;
            st.LowSpeedTicksOnEdge = 0;
            st.EdgeEnteredTick = tick;

            if (st.LocalRecoveryStep == 1)
                return new(ToWp(profile.EntryTarget, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedDist, lateralOffset, 1, false, false, "LOCAL_RECOVERY_1_REALIGN_ENTRY");
            if (st.LocalRecoveryStep == 2)
                return new(ToWp(profile.AlignmentTarget, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedDist, lateralOffset, 2, false, false, "LOCAL_RECOVERY_2_CENTER_LATERAL");
            if (st.LocalRecoveryStep == 3)
                return new(ToWp(profile.CrossingTarget, wp), CtLocalEdgeState.EDGE_CROSSING, true, false, signedDist, lateralOffset, 3, false, false, "LOCAL_RECOVERY_3_REAPPLY_CROSSING");
            if (st.LocalRecoveryStep == 4)
                return new(ToWp(profile.ExitTarget, wp), CtLocalEdgeState.EDGE_EXIT, true, false, signedDist, lateralOffset, 4, false, false, "LOCAL_RECOVERY_4_EXIT_PULL_THROUGH");
            if (st.LocalRecoveryStep == 5)
                return new(ToWp(profile.RecoveryPoint, wp), CtLocalEdgeState.EDGE_APPROACH, true, false, signedDist, lateralOffset, 5, false, false, "LOCAL_RECOVERY_5_RETURN_RECOVERY_POINT");
            if (st.LocalRecoveryStep == 6)
            {
                if (alternativeRoute != null && alternativeRoute.EstimatedP95Seconds <= remainingDeadlineSeconds)
                {
                    st.UsingAlternativeRoute = true;
                    st.ActiveStep = null;
                    AlternativeRouteActivations++;
                    return new(alternativeRoute.Waypoints[0], CtLocalEdgeState.EDGE_APPROACH, false, false, signedDist, lateralOffset, 6, true, false, "LOCAL_RECOVERY_6_PRECERTIFIED_ALT_ROUTE");
                }
                RemainingDeadlineRejections++;
            }

            st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
            st.ActiveStep = null;
            EdgeFailures++;
            return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, signedDist, lateralOffset, MaxLocalRecoverySteps, false, true, "LOCAL_RECOVERY_7_FAIL_CLOSED");
        }

        // FSM interna (Entry -> Alignment -> Crossing -> Exit) dentro do único passo externo!
        if (signedDist < -48.0)
        {
            st.EdgeState = entryLateralValid ? CtLocalEdgeState.EDGE_ENTRY : CtLocalEdgeState.EDGE_ALIGNMENT;
            var tgt = entryLateralValid ? profile.CrossingTarget : profile.AlignmentTarget;
            return new(ToWp(tgt, wp), st.EdgeState, true, false, signedDist, lateralOffset, st.LocalRecoveryStep, false, false, st.EdgeState.ToString());
        }
        if (signedDist < profile.MinSignedCrossingU)
        {
            st.EdgeState = CtLocalEdgeState.EDGE_CROSSING;
            // Se já passou do plano do crossing (signedDist >= 0), puxar pelo ExitTarget para completar MinSignedCrossingU
            var tgt = signedDist >= -8.0 ? profile.ExitTarget : profile.CrossingTarget;
            return new(ToWp(tgt, wp), st.EdgeState, true, false, signedDist, lateralOffset, st.LocalRecoveryStep, false, false, "EDGE_CROSSING_TO_EXIT");
        }

        st.EdgeState = CtLocalEdgeState.EDGE_EXIT;
        return new(ToWp(profile.ExitTarget, wp), st.EdgeState, true, false, signedDist, lateralOffset, st.LocalRecoveryStep, false, false, "EDGE_EXIT_PULL_THROUGH");
    }

    private CtLocalEdgeStepDecision EvaluatePortalChainStep(
        CtSlotEdgeTraversalState st,
        CtRouteWaypoint wp,
        PositioningV4CtPortalChainProfile chain,
        CtCertifiedPhaseRoute activeRoute,
        int tick,
        double curX, double curY,
        int currentNavAreaId,
        double speed2D,
        ref int waypointIndex)
    {
        // Default-deny: confirmar que a rota ativa contém a sequência consecutiva exata da PortalChain
        bool routeMatchesChain = false;
        for (int s = 0; s <= activeRoute.OrderedNavAreas.Length - chain.AllowedAreaSequence.Count; s++)
        {
            if (chain.MatchesExactRouteSequence(activeRoute.OrderedNavAreas, s))
            {
                routeMatchesChain = true;
                break;
            }
        }
        if (!routeMatchesChain)
        {
            st.PortalChainState = CtPortalChainFsmState.EDGE_FAILED;
            st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
            st.LastFailureCategory = "TOPOLOGICAL_DEVIATION";
            PortalChainFailures++;
            EdgeFailures++;
            return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, 0, 0, st.LocalRecoveryStep, false, true, "PORTAL_CHAIN_ROUTE_SEQUENCE_MISMATCH");
        }

        if (st.ActiveStep == null || st.ActiveStep.RouteStepIndex != waypointIndex)
        {
            if (st.ConsumedProfileStepIndices.Contains(waypointIndex))
            {
                ProfileReentryAfterConfirmCount++;
                if (waypointIndex < activeRoute.Waypoints.Length - 1)
                {
                    waypointIndex++;
                    st.WaypointIndex = waypointIndex;
                }
                return new(activeRoute.Waypoints[waypointIndex], CtLocalEdgeState.EDGE_CONFIRMED, true, false, 0, 0, 0, false, false, "PORTAL_CHAIN_SKIP_ALREADY_CONSUMED");
            }

            if (st.ActivatedProfileStepIndices.Contains(waypointIndex))
                ProfileDuplicateActivationCount++;
            else
            {
                st.ActivatedProfileStepIndices.Add(waypointIndex);
                PortalChainActivations++;
                EdgeProfileActivations++;
            }

            st.ActiveStep = new CtProfiledEdgeTraversalStep(
                PlanHash: st.PlanHash,
                RouteHash: st.RouteHash,
                Slot: st.Slot,
                ProfileKey: chain.ProfileKey,
                SourceArea: chain.EntryArea,
                DestinationArea: chain.AnchorExitArea,
                RouteStepIndex: waypointIndex,
                TraversalGeneration: st.TraversalGeneration);
            st.PortalChainState = CtPortalChainFsmState.APPROACH_ENTRY;
            st.EdgeState = CtLocalEdgeState.EDGE_APPROACH;
            st.EdgeEnteredTick = tick; // NUNCA resetado durante recovery steps!
            st.RecoveryStepEnteredTick = -1;
            st.HighestChainSeqIndexObserved = -1;
            st.PortalPlaneCrossed = false;
            st.OffChainAreaSwitches = 0;
            st.LastObservedNavArea = -1;
            st.SteeringSignFlips = 0;
            st.LastSteeringDot = 0.0;
            st.ProgressWindow.Clear();
            st.LastFailureCategory = "NONE";
            st.PendingOffChainDeviation = false;
            st.MaxSignedDistObserved = double.NegativeInfinity;
            st.LastSignedDist = double.NegativeInfinity;
            st.LowSpeedTicksOnEdge = 0;
            st.LocalRecoveryStep = 0;
            st.ConfirmationStage = "APPROACH_ENTRY";
        }

        var gate = chain.PortalPlanes[^1];
        double nx = gate.NormalX, ny = gate.NormalY;
        double tx = -ny, ty = nx;
        double relX = curX - gate.PlanePoint.X;
        double relY = curY - gate.PlanePoint.Y;
        double signedProgress = relX * nx + relY * ny;
        double lateralOffset = relX * tx + relY * ty;
        double anchorDist = Math.Sqrt((chain.ExitTarget.X - curX) * (chain.ExitTarget.X - curX) + (chain.ExitTarget.Y - curY) * (chain.ExitTarget.Y - curY));

        st.LastSignedDist = signedProgress;
        st.LastLateralOffset = lateralOffset;
        if (signedProgress > st.MaxSignedDistObserved) st.MaxSignedDistObserved = signedProgress;
        double backtrack = st.MaxSignedDistObserved > 0.0 ? Math.Max(0.0, st.MaxSignedDistObserved - signedProgress) : 0.0;
        bool isBacktracking = backtrack > chain.MaxBacktrack && !(st.PendingOffChainDeviation && currentNavAreaId == chain.EntryArea);
        if (isBacktracking)
        {
            BacktrackRejections++;
            st.LastFailureCategory = "BACKTRACK";
        }

        bool lateralValid = lateralOffset >= chain.LateralCorridors.MinLateralU && lateralOffset <= chain.LateralCorridors.MaxLateralU;
        int seqIdx = -1;
        bool inChain = currentNavAreaId > 0 && chain.TryGetSequenceIndex(currentNavAreaId, out seqIdx);
        bool monotonicOk = true;
        if (inChain)
        {
            if (seqIdx >= st.HighestChainSeqIndexObserved)
                st.HighestChainSeqIndexObserved = seqIdx;
            else if (st.HighestChainSeqIndexObserved - seqIdx > 1)
                monotonicOk = false;
        }

        // Rastrear trocas off-chain (ex.: 1435 <-> 1459 ou área desconhecida após entrada) e inversões de steering
        bool isPreEntryApproach = currentNavAreaId == 1535 && st.HighestChainSeqIndexObserved <= 0;
        bool isOffChain = (currentNavAreaId > 0 && !inChain && !isPreEntryApproach) ||
                          (currentNavAreaId <= 0 && st.HighestChainSeqIndexObserved >= 0);
        if (isOffChain)
        {
            st.PendingOffChainDeviation = true;
            if (currentNavAreaId != st.LastObservedNavArea)
            {
                st.OffChainAreaSwitches++;
                TopologicalDeviationDetections++;
            }
        }
        st.LastObservedNavArea = currentNavAreaId;

        if (signedProgress >= gate.MinSignedProgressU && !isOffChain && !st.PendingOffChainDeviation)
            st.PortalPlaneCrossed = true;

        double toExitX = chain.ExitTarget.X - curX;
        double toExitY = chain.ExitTarget.Y - curY;
        double steerDot = toExitX * nx + toExitY * ny;
        if (st.LastSteeringDot != 0.0 && Math.Sign(steerDot) != Math.Sign(st.LastSteeringDot) && Math.Sign(steerDot) != 0)
            st.SteeringSignFlips++;
        if (steerDot != 0.0) st.LastSteeringDot = steerDot;

        // Janela deslizante de 32 ticks para net forward progress e redução de distância ao AnchorExitArea
        st.ProgressWindow.Enqueue((tick, signedProgress, anchorDist));
        while (st.ProgressWindow.Count > 1 && (tick - st.ProgressWindow.Peek().Tick) > chain.RecoveryPolicy.NetForwardProgressWindowTicks)
            st.ProgressWindow.Dequeue();
        var winOld = st.ProgressWindow.Peek();
        bool windowFull = (tick - winOld.Tick) >= chain.RecoveryPolicy.NetForwardProgressWindowTicks;
        double netForward = signedProgress - winOld.SignedProgress;
        double anchorDistReduction = winOld.AnchorDist - anchorDist;

        // 1. Timeout global do perfil (EdgeEnteredTick NUNCA é resetado durante recovery ou reentrada!)
        double totalElapsedMs = (tick - st.EdgeEnteredTick) * (1000.0 / 64.0);
        if (totalElapsedMs > chain.LocalTimeoutMs)
        {
            st.PortalChainState = CtPortalChainFsmState.EDGE_FAILED;
            st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
            st.LastFailureCategory = "TIMEOUT";
            st.ActiveStep = null;
            PortalChainFailures++;
            EdgeFailures++;
            return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, true, "PORTAL_CHAIN_TIMEOUT_EDGE_FAILED");
        }

        // 2. Gate 3A-R1 (Defeito Crítico #2): Política de PendingOffChainDeviation (default-deny, ANTES de confirmed!)
        // Enquanto PendingOffChainDeviation == true, EDGE_CONFIRMED é estritamente proibido (mesmo em 1446).
        // Única resolução autorizada: reentrada limpa em EntryArea (1451), limpando gates/progresso,
        // preservando LocalRecoveryStep e EdgeEnteredTick, e nunca confirmando no mesmo tick.
        if (st.PendingOffChainDeviation)
        {
            if (currentNavAreaId == chain.EntryArea)
            {
                st.PendingOffChainDeviation = false;
                st.PortalPlaneCrossed = false;
                st.HighestChainSeqIndexObserved = 0;
                st.MaxSignedDistObserved = double.NegativeInfinity;
                st.LastSignedDist = double.NegativeInfinity;
                st.ProgressWindow.Clear();
                st.LowSpeedTicksOnEdge = 0;
                st.RecoveryStepEnteredTick = -1;
                st.PortalChainState = CtPortalChainFsmState.ALIGN_TO_PORTAL;
                st.EdgeState = CtLocalEdgeState.EDGE_ALIGNMENT;
                st.ConfirmationStage = "PORTAL_CHAIN_REENTRY_RESET_AT_1451";
                OffChainReentryResets++;
                return new(ToWp(chain.AlignmentTarget, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "PORTAL_CHAIN_REENTRY_RESET_AT_1451");
            }

            if (currentNavAreaId == chain.AnchorExitArea)
            {
                OffChainBypassBlocks++;
                st.LastFailureCategory = "OFF_CHAIN_BYPASS_BLOCKED";
            }
            else if (isOffChain)
            {
                st.LastFailureCategory = "TOPOLOGICAL_DEVIATION";
            }
        }

        // 3. Condição de EDGE_CONFIRMED (somente se !PendingOffChainDeviation, !RECOVERY, AnchorExitArea = 1446 + todos os invariantes)
        bool confirmed =
            !st.PendingOffChainDeviation &&
            st.PortalChainState != CtPortalChainFsmState.RECOVERY &&
            (!chain.ConfirmationPolicy.RequirePortalPlaneCrossed || st.PortalPlaneCrossed) &&
            (!chain.ConfirmationPolicy.RequireSignedProgress || signedProgress >= chain.MinForwardProgress) &&
            (!chain.ConfirmationPolicy.RequireLateralCorridor || lateralValid) &&
            (!chain.ConfirmationPolicy.RequireCurrentAreaEqualsAnchorExit || currentNavAreaId == chain.AnchorExitArea) &&
            (!chain.ConfirmationPolicy.RequireZeroBacktrack || !isBacktracking) &&
            monotonicOk && !isOffChain;

        if (confirmed)
        {
            st.PortalChainState = CtPortalChainFsmState.EDGE_CONFIRMED;
            st.EdgeState = CtLocalEdgeState.EDGE_CONFIRMED;
            st.ConfirmationStage = "PORTAL_CHAIN_CONFIRMED_IN_ANCHOR";
            PortalChainConfirmations++;
            ExitCorridorConfirmations++;
            st.ConsumedProfileStepIndices.Add(waypointIndex);
            st.ActiveStep = null;
            st.LowSpeedTicksOnEdge = 0;
            st.LocalRecoveryStep = 0;
            st.RecoveryStepEnteredTick = -1;

            if (waypointIndex < activeRoute.Waypoints.Length - 1 && waypointIndex > st.LastConfirmedWaypointIndex)
            {
                st.LastConfirmedWaypointIndex = waypointIndex;
                waypointIndex++;
                st.WaypointIndex = waypointIndex;
                st.EdgeEnteredTick = tick;
                return new(activeRoute.Waypoints[waypointIndex], CtLocalEdgeState.EDGE_CONFIRMED, true, false, signedProgress, lateralOffset, 0, false, false, "PORTAL_CHAIN_EDGE_CONFIRMED");
            }
            return new(wp, CtLocalEdgeState.EDGE_CONFIRMED, true, false, signedProgress, lateralOffset, 0, false, false, "PORTAL_CHAIN_EDGE_CONFIRMED_FINAL");
        }

        // 4. Detecção de stall de baixa velocidade e oscilação combinada de alta velocidade (84-140 u/s)
        if (speed2D < 28.0 && (tick - st.EdgeEnteredTick) > 16)
            st.LowSpeedTicksOnEdge++;
        else if (speed2D >= 80.0 && st.LowSpeedTicksOnEdge > 0 && netForward >= chain.RecoveryPolicy.MinNetForwardProgressU)
            st.LowSpeedTicksOnEdge = 0;

        bool lowSpeedStall = st.LowSpeedTicksOnEdge >= LowSpeedStallThresholdTicks;
        bool highSpeedOscillation =
            (windowFull && netForward < chain.RecoveryPolicy.MinNetForwardProgressU && anchorDistReduction < chain.RecoveryPolicy.MinAnchorDistanceReductionU) ||
            st.OffChainAreaSwitches >= chain.RecoveryPolicy.MaxOffChainAreaSwitches ||
            st.SteeringSignFlips >= 3;

        if (st.PendingOffChainDeviation && currentNavAreaId == chain.AnchorExitArea)
        {
            st.LastFailureCategory = "OFF_CHAIN_BYPASS_BLOCKED";
        }
        else if (highSpeedOscillation)
        {
            HighSpeedOscillationDetections++;
            st.LastFailureCategory = "HIGH_SPEED_OSCILLATION";
        }
        else if (lowSpeedStall)
        {
            st.LastFailureCategory = "LOW_SPEED_STALL";
        }
        else if (isOffChain)
        {
            st.LastFailureCategory = "TOPOLOGICAL_DEVIATION";
        }

        // 5. Gestão de RECOVERY persistente (24 ticks por passo, máx 3 passos, SEM reset de EdgeEnteredTick)
        if (st.PortalChainState == CtPortalChainFsmState.RECOVERY)
        {
            // Progresso válido dentro da cadeia cancela recovery SOMENTE se não houver PendingOffChainDeviation!
            bool recoveredValidProgress = !st.PendingOffChainDeviation && inChain && !isBacktracking && lateralValid && netForward >= chain.RecoveryPolicy.MinNetForwardProgressU;
            if (recoveredValidProgress)
            {
                LocalRecoverySuccesses++;
                st.PortalChainState = currentNavAreaId == chain.AnchorExitArea
                    ? CtPortalChainFsmState.ACQUIRE_ANCHOR_EXIT
                    : CtPortalChainFsmState.ENTER_PORTAL_CHAIN;
                st.RecoveryStepEnteredTick = -1;
            }
            else
            {
                PersistentRecoveryTicksTotal++;
                int stepElapsed = tick - st.RecoveryStepEnteredTick;
                if (stepElapsed < chain.RecoveryPolicy.PersistentStepHoldTicks)
                {
                    var recTgt = (st.PendingOffChainDeviation || st.LocalRecoveryStep == 1) ? chain.AlignmentTarget : chain.CrossingTargets[0];
                    return new(ToWp(recTgt, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, $"PORTAL_CHAIN_RECOVERY_HOLD_STEP{st.LocalRecoveryStep}");
                }

                // Fim dos 24 ticks sem recuperação -> próximo passo ou EDGE_FAILED determinístico
                st.LocalRecoveryStep++;
                LocalRecoveryAttempts++;
                if (st.LocalRecoveryStep > chain.RecoveryPolicy.MaxRecoverySteps)
                {
                    st.PortalChainState = CtPortalChainFsmState.EDGE_FAILED;
                    st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
                    st.LastFailureCategory = st.PendingOffChainDeviation ? "OFF_CHAIN_RECOVERY_EXHAUSTED" : "RECOVERY_EXHAUSTED";
                    st.ActiveStep = null;
                    PortalChainFailures++;
                    EdgeFailures++;
                    return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, signedProgress, lateralOffset, chain.RecoveryPolicy.MaxRecoverySteps, false, true, "PORTAL_CHAIN_RECOVERY_EXHAUSTED_EDGE_FAILED");
                }
                st.RecoveryStepEnteredTick = tick;
                var nextRecTgt = st.PendingOffChainDeviation ? chain.AlignmentTarget : (st.LocalRecoveryStep == 2 ? chain.CrossingTargets[0] : chain.CrossingTargets[^1]);
                return new(ToWp(nextRecTgt, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, $"PORTAL_CHAIN_RECOVERY_STEP{st.LocalRecoveryStep}");
            }
        }

        if (st.PendingOffChainDeviation || isOffChain || highSpeedOscillation || lowSpeedStall || isBacktracking)
        {
            st.LocalRecoveryStep++;
            LocalRecoveryAttempts++;
            st.LowSpeedTicksOnEdge = 0;
            if (st.LocalRecoveryStep > chain.RecoveryPolicy.MaxRecoverySteps)
            {
                st.PortalChainState = CtPortalChainFsmState.EDGE_FAILED;
                st.EdgeState = CtLocalEdgeState.EDGE_FAILED;
                st.LastFailureCategory = st.PendingOffChainDeviation ? "OFF_CHAIN_RECOVERY_EXHAUSTED" : "RECOVERY_EXHAUSTED";
                st.ActiveStep = null;
                PortalChainFailures++;
                EdgeFailures++;
                return new(wp, CtLocalEdgeState.EDGE_FAILED, true, false, signedProgress, lateralOffset, chain.RecoveryPolicy.MaxRecoverySteps, false, true, "PORTAL_CHAIN_RECOVERY_EXHAUSTED_EDGE_FAILED");
            }
            st.PortalChainState = CtPortalChainFsmState.RECOVERY;
            st.EdgeState = CtLocalEdgeState.EDGE_ALIGNMENT;
            st.RecoveryStepEnteredTick = tick;
            PersistentRecoveryTicksTotal++;
            var recTgt = (st.PendingOffChainDeviation || st.LocalRecoveryStep == 1) ? chain.AlignmentTarget : chain.CrossingTargets[0];
            return new(ToWp(recTgt, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, $"PORTAL_CHAIN_ENTER_RECOVERY_STEP{st.LocalRecoveryStep}_{st.LastFailureCategory}");
        }

        // 5. Estados normais da FSM (APPROACH_ENTRY -> ALIGN_TO_PORTAL -> ENTER_PORTAL_CHAIN -> FOLLOW_ORDERED_TRANSIT -> ACQUIRE_ANCHOR_EXIT)
        if (currentNavAreaId == chain.AnchorExitArea)
        {
            st.PortalChainState = CtPortalChainFsmState.ACQUIRE_ANCHOR_EXIT;
            st.EdgeState = CtLocalEdgeState.EDGE_EXIT;
            st.ConfirmationStage = "ACQUIRE_ANCHOR_EXIT";
            return new(ToWp(chain.ExitTarget, wp), CtLocalEdgeState.EDGE_EXIT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "ACQUIRE_ANCHOR_EXIT");
        }
        if (inChain && currentNavAreaId != chain.EntryArea)
        {
            st.PortalChainState = CtPortalChainFsmState.FOLLOW_ORDERED_TRANSIT;
            st.EdgeState = CtLocalEdgeState.EDGE_CROSSING;
            st.ConfirmationStage = "FOLLOW_ORDERED_TRANSIT";
            return new(ToWp(chain.ExitTarget, wp), CtLocalEdgeState.EDGE_CROSSING, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "FOLLOW_ORDERED_TRANSIT");
        }
        if (signedProgress < -30.0)
        {
            if (Math.Abs(lateralOffset) > 18.0)
            {
                st.PortalChainState = CtPortalChainFsmState.ALIGN_TO_PORTAL;
                st.EdgeState = CtLocalEdgeState.EDGE_ALIGNMENT;
                st.ConfirmationStage = "ALIGN_TO_PORTAL";
                return new(ToWp(chain.AlignmentTarget, wp), CtLocalEdgeState.EDGE_ALIGNMENT, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "ALIGN_TO_PORTAL");
            }
            st.PortalChainState = CtPortalChainFsmState.APPROACH_ENTRY;
            st.EdgeState = CtLocalEdgeState.EDGE_APPROACH;
            st.ConfirmationStage = "APPROACH_ENTRY";
            return new(ToWp(chain.CrossingTargets[0], wp), CtLocalEdgeState.EDGE_APPROACH, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "APPROACH_ENTRY");
        }

        st.PortalChainState = CtPortalChainFsmState.ENTER_PORTAL_CHAIN;
        st.EdgeState = CtLocalEdgeState.EDGE_ENTRY;
        st.ConfirmationStage = "ENTER_PORTAL_CHAIN";
        var enterTgt = signedProgress < -6.0 ? chain.CrossingTargets[^1] : chain.ExitTarget;
        return new(ToWp(enterTgt, wp), CtLocalEdgeState.EDGE_ENTRY, true, false, signedProgress, lateralOffset, st.LocalRecoveryStep, false, false, "ENTER_PORTAL_CHAIN");
    }

    private static CtRouteWaypoint ToWp(CtVec3 v, CtRouteWaypoint template) =>
        new(v.X, v.Y, v.Z, template.AreaId, template.IsPortalMidpoint, template.IsFinalSpot, template.SourceAreaId, template.ProfileKey, template.IsProfiledEdgeStep);
}
