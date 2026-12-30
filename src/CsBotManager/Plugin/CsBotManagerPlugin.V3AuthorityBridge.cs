using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Commands;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Serialization;
using CsBotManager.Tactics;
using CsBotManager.Telemetry;
using CsBotManager.Utility;

namespace CsBotManager;

public partial class CsBotManagerPlugin
{
    private RouteExecutionTelemetrySnapshot BuildV3RouteTelemetrySnapshot(
        ActiveCanarySession? sess,
        PositioningV3ActiveGrantState grant,
        int tick,
        bool isReached,
        bool hasContact = false,
        bool damagePostGrant = false,
        bool hostileUtilPostGrant = false,
        bool inCombatPostGrant = false,
        bool planChangedPostGrant = false,
        bool roleChangedPostGrant = false,
        bool spotOccupied = false,
        bool routeValid = true,
        bool routeTimeout = false,
        bool roundEnded = false,
        string triggerField = "")
    {
        var bot = Utilities.GetPlayerFromSlot(grant.BotSlot);
        var pawn = bot?.PlayerPawn.Value;
        var org = pawn?.AbsOrigin;
        float vx = pawn?.AbsVelocity?.X ?? 0f;
        float vy = pawn?.AbsVelocity?.Y ?? 0f;
        float speed = MathF.Sqrt(vx * vx + vy * vy);
        float px = org?.X ?? sess?.LastX ?? 0f;
        float py = org?.Y ?? sess?.LastY ?? 0f;
        float pz = org?.Z ?? sess?.LastZ ?? 0f;
        float tx = grant.CommitSnapshot.TargetX;
        float ty = grant.CommitSnapshot.TargetY;
        float tz = grant.CommitSnapshot.TargetZ;
        double physDist = (tx != 0f || ty != 0f)
            ? Math.Round(Math.Sqrt((px - tx) * (px - tx) + (py - ty) * (py - ty) + (pz - tz) * (pz - tz)), 1)
            : (sess?.LastPhysicalDistanceToDestination ?? -1.0);
        double initNav = sess?.InitialNavDistanceToDestination > 0 ? sess.InitialNavDistanceToDestination : grant.CommitSnapshot.InitialNavDistance;
        double remNav = sess?.LastNavDistanceToDestination > 0 ? sess.LastNavDistanceToDestination : physDist;
        double progress = initNav > 1.0 && remNav >= 0.0
            ? Math.Clamp(1.0 - (remNav / initNav), 0.0, 1.0)
            : (isReached ? 1.0 : 0.0);
        double expDist = sess?.Route.ExpectedDistance > 0 ? sess.Route.ExpectedDistance : initNav;
        double travDist = sess?.TraveledDistance ?? 0.0;
        double detour = (isReached && expDist > 1.0 && travDist > 0.0) ? Math.Round(travDist / expDist, 3) : -1.0;

        var built = new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = sess?.StartTick ?? grant.RouteStartTick,
            PosX = px,
            PosY = py,
            PosZ = pz,
            TargetX = tx,
            TargetY = ty,
            TargetZ = tz,
            InitialNavDistance = initNav,
            RemainingNavDistance = remNav,
            PhysicalDistanceToTarget = physDist,
            SpeedAtTarget = speed > 0f ? speed : (sess?.LastSpeedAtTarget ?? 0f),
            ProgressRatio = Math.Round(progress, 3),
            WaypointsCompleted = sess?.WaypointIndex ?? 0,
            TotalWaypoints = sess?.Route.OrderedWaypoints.Count ?? grant.CommitSnapshot.TotalWaypoints,
            PortalState = sess != null && !string.IsNullOrEmpty(sess.LastBlockCause) ? sess.LastBlockCause : "NONE",
            QueueState = (sess?.WaitingForScheduledRelease ?? false) ? $"WAITING_{sess.ScheduledWaitMs}MS" : "CLEAR",
            RecoveryState = sess != null && sess.IsNeuralRedirectSession && sess.LocalRecoveryState != LocalRecoveryState.NOT_STARTED
                ? sess.LocalRecoveryState.ToString()
                : ((sess?.RecoveryActive ?? false) ? (sess.RecoveryStrategy ?? "ACTIVE") : "INACTIVE"),
            Contact = hasContact,
            Damage = damagePostGrant,
            HostileUtility = hostileUtilPostGrant,
            InCombat = inCombatPostGrant,
            PlanChanged = planChangedPostGrant,
            RoleChanged = roleChangedPostGrant,
            SpotOccupied = spotOccupied,
            RouteValid = routeValid,
            RouteTimeout = routeTimeout,
            RoundEnded = roundEnded,
            DestinationEventObserved = isReached || (sess?.DestinationEventObserved ?? false),
            FinalWaypointReached = sess?.FinalWaypointReached ?? isReached,
            PhysicalToleranceReached = sess?.PhysicalToleranceReached ?? (physDist >= 0 && physDist <= 135.0),
            DwellStarted = isReached || grant.DwellStarted || (sess?.DwellStartedTick.HasValue ?? false),
            DwellCompleted = isReached || (sess?.DwellCompleted ?? false),
            DwellDurationSeconds = sess?.DwellDurationSeconds ?? grant.DwellDurationSeconds,
            ArrivalStatus = sess?.ArrivalStatus ?? (isReached ? "ON_TIME" : "PENDING"),
            DetourRatio = detour,
            TraveledDistance = travDist,
            ExpectedDistance = expDist,
            FallbackTriggerField = triggerField,
            PreRecoveryBlockedDurationMs = sess?.PreRecoveryBlockedDurationMs ?? grant.PreRecoveryBlockedDurationMs,
            RecoveryActiveDurationMs = sess?.RecoveryActiveDurationMs ?? grant.RecoveryActiveDurationMs,
            PostRecoveryBlockedDurationMs = sess?.PostRecoveryBlockedDurationMs ?? grant.PostRecoveryBlockedDurationMs,
            LocalRecoveryStateName = (sess?.LocalRecoveryState ?? grant.LocalRecoveryState).ToString(),
            RecoveryDetourRatio = sess?.RecoveryDetourRatio ?? grant.RecoveryDetourRatio,
            ExpectedRecoveryNavDistance = sess?.ExpectedRecoveryNavDistance ?? grant.ExpectedRecoveryNavDistance,
            ActualRecoveryDistance = sess?.ActualRecoveryDistance ?? grant.ActualRecoveryDistance
        };

        // Marco 2B.10.17.9 §FASE C: anexa a evidencia de ocupacao do tick corrente (ou do tick
        // imediatamente anterior) ao snapshot terminal, sem alterar nenhum gate de decisao.
        if (_latestOccupancyDecisionBySlot.TryGetValue(grant.BotSlot, out var occ)
            && Math.Abs(occ.Tick - tick) <= 2)
        {
            return built.WithOccupancy(occ.Decision);
        }
        return built;
    }

    private RouteExecutionTelemetrySnapshot BuildV3TrRouteTelemetrySnapshot(
        ActiveCanarySession? sess,
        TrSingleActiveGrantState grant,
        int tick,
        bool isReached,
        bool hasContact = false,
        bool damagePostGrant = false,
        bool hostileUtilPostGrant = false,
        bool inCombatPostGrant = false,
        bool planChangedPostGrant = false,
        bool roleChangedPostGrant = false,
        bool spotOccupied = false,
        bool routeValid = true,
        bool routeTimeout = false,
        bool roundEnded = false,
        string triggerField = "")
    {
        var bot = Utilities.GetPlayerFromSlot(grant.BotSlot);
        var pawn = bot?.PlayerPawn.Value;
        var org = pawn?.AbsOrigin;
        float vx = pawn?.AbsVelocity?.X ?? 0f;
        float vy = pawn?.AbsVelocity?.Y ?? 0f;
        float speed = MathF.Sqrt(vx * vx + vy * vy);
        float px = org?.X ?? sess?.LastX ?? 0f;
        float py = org?.Y ?? sess?.LastY ?? 0f;
        float pz = org?.Z ?? sess?.LastZ ?? 0f;
        float tx = grant.FrozenSnapshot.TargetX;
        float ty = grant.FrozenSnapshot.TargetY;
        float tz = grant.FrozenSnapshot.TargetZ;
        double physDist = (tx != 0f || ty != 0f)
            ? Math.Round(Math.Sqrt((px - tx) * (px - tx) + (py - ty) * (py - ty) + (pz - tz) * (pz - tz)), 1)
            : (sess?.LastPhysicalDistanceToDestination ?? -1.0);
        double initNav = sess?.InitialNavDistanceToDestination > 0 ? sess.InitialNavDistanceToDestination : grant.FrozenSnapshot.InitialNavDistance;
        double remNav = sess?.LastNavDistanceToDestination > 0 ? sess.LastNavDistanceToDestination : physDist;
        double progress = initNav > 1.0 && remNav >= 0.0
            ? Math.Clamp(1.0 - (remNav / initNav), 0.0, 1.0)
            : (isReached ? 1.0 : 0.0);
        double expDist = sess?.Route.ExpectedDistance > 0 ? sess.Route.ExpectedDistance : initNav;
        double travDist = sess?.TraveledDistance ?? 0.0;
        double detour = isReached ? sess?.GetTrOfficialDetour(expDist) ?? -1.0 : -1.0;

        var built = new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = sess?.StartTick ?? grant.RouteStartTick,
            PosX = px,
            PosY = py,
            PosZ = pz,
            TargetX = tx,
            TargetY = ty,
            TargetZ = tz,
            InitialNavDistance = initNav,
            RemainingNavDistance = remNav,
            PhysicalDistanceToTarget = physDist,
            SpeedAtTarget = speed > 0f ? speed : (sess?.LastSpeedAtTarget ?? 0f),
            ProgressRatio = Math.Round(progress, 3),
            WaypointsCompleted = sess?.WaypointIndex ?? 0,
            TotalWaypoints = sess?.Route.OrderedWaypoints.Count ?? grant.FrozenSnapshot.TotalWaypoints,
            PortalState = sess != null && !string.IsNullOrEmpty(sess.LastBlockCause) ? sess.LastBlockCause : "NONE",
            QueueState = (sess?.WaitingForScheduledRelease ?? false) ? $"WAITING_{sess.ScheduledWaitMs}MS" : "CLEAR",
            RecoveryState = sess != null && sess.IsNeuralRedirectSession && sess.LocalRecoveryState != LocalRecoveryState.NOT_STARTED
                ? sess.LocalRecoveryState.ToString()
                : ((sess?.RecoveryActive ?? false) ? (sess.RecoveryStrategy ?? "ACTIVE") : "INACTIVE"),
            Contact = hasContact,
            Damage = damagePostGrant,
            HostileUtility = hostileUtilPostGrant,
            InCombat = inCombatPostGrant,
            PlanChanged = planChangedPostGrant,
            RoleChanged = roleChangedPostGrant,
            SpotOccupied = spotOccupied,
            RouteValid = routeValid,
            RouteTimeout = routeTimeout,
            RoundEnded = roundEnded,
            DestinationEventObserved = isReached || (sess?.DestinationEventObserved ?? false),
            FinalWaypointReached = sess?.FinalWaypointReached ?? isReached,
            PhysicalToleranceReached = sess?.PhysicalToleranceReached ?? (physDist >= 0 && physDist <= 135.0),
            DwellStarted = isReached || grant.DwellStarted || (sess?.DwellStartedTick.HasValue ?? false),
            DwellCompleted = isReached || (sess?.DwellCompleted ?? false),
            DwellDurationSeconds = sess?.DwellDurationSeconds ?? grant.DwellDurationSeconds,
            ArrivalStatus = sess?.ArrivalStatus ?? (isReached ? "ON_TIME" : "PENDING"),
            DetourRatio = detour,
            TraveledDistance = travDist,
            TraveledAtArrival = sess?.TraveledAtArrival,
            MovementDuringDwell = sess?.MovementDuringDwell,
            TotalPhysicalMovement = sess?.TraveledDistance,
            DwellResetCount = sess?.DwellResetCount,
            ExpectedDistance = expDist,
            FallbackTriggerField = triggerField,
        };

        if (_latestOccupancyDecisionBySlot.TryGetValue(grant.BotSlot, out var occ)
            && Math.Abs(occ.Tick - tick) <= 2)
        {
            return built.WithOccupancy(occ.Decision);
        }
        return built;
    }

    private void EmitRoundLifecycleMarker(string eventType, long runtimeRoundInstanceId, int scoreRoundId, int tick)
    {
        try
        {
            var obj = new
            {
                EventType = eventType,
                RunId = _runId,
                PluginInstanceId = _pluginInstanceId,
                ProcessId = _processId,
                DllSha256 = _dllSha256,
                RuntimeRoundInstanceId = runtimeRoundInstanceId,
                RoundId = scoreRoundId,
                Tick = tick,
                UtcTimestamp = DateTime.UtcNow.ToString("O")
            };
            EnsureOpeningLifecycleWriter().EnqueueLine(System.Text.Json.JsonSerializer.Serialize(obj));
        }
        catch { }
    }

    private void EmitRunMarker(string eventType, bool cleanShutdown)
    {
        try
        {
            var obj = new
            {
                EventType = eventType,
                RunId = _runId,
                PluginInstanceId = _pluginInstanceId,
                ProcessId = _processId,
                DllSha256 = _dllSha256,
                StartedUtc = _runStartedUtc,
                FinishedUtc = cleanShutdown ? DateTime.UtcNow.ToString("O") : string.Empty,
                CanaryMode = _openingCanaryGuard.Mode.ToString(),
                CleanShutdown = cleanShutdown,
            };
            EnsureOpeningLifecycleWriter().EnqueueLine(System.Text.Json.JsonSerializer.Serialize(obj));
        }
        catch { }
    }

    private bool EmitAssignmentLifecycleRecord(OpeningAssignmentLifecycleRecord rec)
    {
        try
        {
            if (rec.EventType == "OPENING_ASSIGNMENT_TERMINAL" && !_terminatedAssignments.Add($"{_runId}:{rec.AssignmentId}"))
            {
                _duplicateTerminalAttempts++;
                return false;
            }
            var enriched = rec with
            {
                RunId = _runId,
                PluginInstanceId = _pluginInstanceId,
                ProcessId = _processId,
                DllSha256 = _dllSha256,
                UtcTimestamp = DateTime.UtcNow.ToString("O"),
            };
            EnsureOpeningLifecycleWriter().EnqueueLine(System.Text.Json.JsonSerializer.Serialize(enriched));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TryDispatchLowHpFinisherHe(float now)
    {
        if (_locomotionDriver == null || _teamObservedEnemyDamage.IsEmpty) return;
        foreach (var kv in _teamObservedEnemyDamage.ToArray())
        {
            var rec = kv.Value;
            float age = now - rec.LastSeenAt;
            if (age > 4.5f)
            {
                _teamObservedEnemyDamage.TryRemove(kv.Key, out _);
                continue;
            }
            if (age < 0.6f || rec.DamageDealtByTeam < 45) continue;

            var team = kv.Key.Team;
            if (!IsTeamControlledByCsBot(team)) continue;
            var candidates = GetActivePlayers()
                .Where(b => b != null && b.IsValid && b.IsBot && b.PawnIsAlive && b.Team == team &&
                            !(b.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false) &&
                            BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 44) &&
                            !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
                            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _))
                .ToList();

            foreach (var bot in candidates)
            {
                var orig = bot.PlayerPawn.Value?.AbsOrigin;
                if (orig == null) continue;
                float dx = rec.LastSeenX - orig.X;
                float dy = rec.LastSeenY - orig.Y;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist < 280.0f || dist > 680.0f) continue;

                if (_locomotionDriver.TryThrowUtility(
                        bot, 44, rec.LastSeenX, rec.LastSeenY, rec.LastSeenZ,
                        "ContextualLowHpFinisherHE", out _, out _, out _, out _))
                {
                    _teamObservedEnemyDamage.TryRemove(kv.Key, out _);
                    break;
                }
            }
        }
    }

    internal static bool? TryTraceSolidWallBetween(
        float ax, float ay, float az,
        float bx, float by, float bz,
        float minClearFraction = 0.985f)
    {
        try
        {
            var start = new Vector(ax, ay, az);
            var end = new Vector(bx, by, bz);
            var opts = new TraceOptions { InteractsWith = (Contents)0x3001UL };
            var res = Trace.TraceEndShape(start, end, null, opts);
            return res.Fraction < minClearFraction;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// M4: Verificacao fisica de volume (TraceHullShape + Masks.PlayerSolidBrushOnly) para recovery de navegacao TR V4.
    /// Mede piso fisico real na origem/destino (eliminando erro de offset NavMesh +3.5..+5.7u), varre hull do corpo
    /// estritamente acima de sv_stepsize=18u (z+18.5..z+66.5) e, em piso fisicamente plano, so rejeita impacto em z+10
    /// se a altura medida do obstaculo exceder sv_stepsize=18u (evitando falso positivo em degraus/meios-fios caminhaveis).
    /// Zero impacto em ticks normais (invocado somente sob recovery ativo). Retorna null em erro (fail-closed).
    /// </summary>
    internal static bool? TryTraceNavigationHullBetween(
        float ax, float ay, float az,
        float bx, float by, float bz,
        float minClearFraction = 0.985f)
    {
        try
        {
            var opts = new TraceOptions { InteractsWith = (Contents)Masks.PlayerSolidBrushOnly };

            // 1. Medir piso fisico real (eliminando offset vertical NavMesh +3.5..+5.7u em piso plano)
            const float floorProbeUp = 24.0f;
            const float floorProbeSpan = 48.0f;
            var startFloor = Trace.TraceEndShape(
                new Vector(ax, ay, az + floorProbeUp),
                new Vector(ax, ay, az + floorProbeUp - floorProbeSpan),
                null, opts);
            float physStartZ = (startFloor.Fraction > 0.01f && startFloor.Fraction < 0.999f)
                ? (az + floorProbeUp - startFloor.Fraction * floorProbeSpan)
                : az;

            var endFloor = Trace.TraceEndShape(
                new Vector(bx, by, bz + floorProbeUp),
                new Vector(bx, by, bz + floorProbeUp - floorProbeSpan),
                null, opts);
            float physEndZ = (endFloor.Fraction > 0.01f && endFloor.Fraction < 0.999f)
                ? (bz + floorProbeUp - endFloor.Fraction * floorProbeSpan)
                : bz;

            // 2. Hull principal acima de sv_stepsize=18u: [physZ+18.5 .. physZ+66.5] com largura 29x29u
            float upperStartZ = physStartZ + 18.5f;
            float upperEndZ = (physEndZ > physStartZ && (physEndZ - physStartZ) <= 6.5f)
                ? upperStartZ
                : (physEndZ + 18.5f);
            var upperRes = Trace.TraceHullShape(
                new Vector(ax, ay, upperStartZ),
                new Vector(bx, by, upperEndZ),
                new Vector(-14.5f, -14.5f, 0.0f),
                new Vector(14.5f, 14.5f, 48.0f),
                null,
                opts);
            if (upperRes.Fraction < minClearFraction)
                return true;

            // 3. Verificacao baixa em piso fisicamente plano: so bloqueia se topo do obstaculo exceder sv_stepsize (18u)
            if (MathF.Abs(physEndZ - physStartZ) <= 4.0f)
            {
                var lowRes = Trace.TraceHullShape(
                    new Vector(ax, ay, physStartZ + 10.0f),
                    new Vector(bx, by, physEndZ + 10.0f),
                    new Vector(-12.0f, -12.0f, 0.0f),
                    new Vector(12.0f, 12.0f, 8.0f),
                    null,
                    opts);
                if (lowRes.Fraction < minClearFraction)
                {
                    float dx = bx - ax, dy = by - ay;
                    float segLen = MathF.Sqrt(dx * dx + dy * dy);
                    float stepAlong = MathF.Min(segLen, lowRes.Fraction * segLen + 4.0f);
                    float px = segLen > 1e-3f ? (ax + dx * (stepAlong / segLen)) : bx;
                    float py = segLen > 1e-3f ? (ay + dy * (stepAlong / segLen)) : by;
                    const float topProbeUp = 22.0f;
                    const float topProbeSpan = 26.0f;
                    var topRes = Trace.TraceEndShape(
                        new Vector(px, py, physStartZ + topProbeUp),
                        new Vector(px, py, physStartZ + topProbeUp - topProbeSpan),
                        null, opts);
                    if (topRes.Fraction <= 0.01f)
                        return true;
                    float hitTopZ = physStartZ + topProbeUp - topRes.Fraction * topProbeSpan;
                    if ((hitTopZ - physStartZ) > 18.0f)
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Helper diagnostico exclusivo do cenario B1_M4_LOW_OBSTACLE_HULL_PROBE (zero chamadas em partida normal).
    /// </summary>
    internal static (float? F10, float? F19, float? F24) ProbeNavigationHullFractions(
        float ax, float ay, float az,
        float bx, float by, float bz)
    {
        float? f10 = null, f19 = null, f24 = null;
        try
        {
            var hullOpts = new TraceOptions { InteractsWith = (Contents)Masks.PlayerSolidBrushOnly };
            f10 = Trace.TraceHullShape(
                new Vector(ax, ay, az + 10.0f),
                new Vector(bx, by, bz + 10.0f),
                new Vector(-12.0f, -12.0f, 0.0f),
                new Vector(12.0f, 12.0f, 16.0f),
                null,
                hullOpts).Fraction;
        }
        catch { }
        try
        {
            var hullOpts = new TraceOptions { InteractsWith = (Contents)Masks.PlayerSolidBrushOnly };
            f19 = Trace.TraceHullShape(
                new Vector(ax, ay, az + 19.0f),
                new Vector(bx, by, bz + 19.0f),
                new Vector(-14.0f, -14.0f, 0.0f),
                new Vector(14.0f, 14.0f, 44.0f),
                null,
                hullOpts).Fraction;
        }
        catch { }
        try
        {
            var lineOpts = new TraceOptions { InteractsWith = (Contents)0x3001UL };
            f24 = Trace.TraceEndShape(
                new Vector(ax, ay, az + 24.0f),
                new Vector(bx, by, bz + 24.0f),
                null,
                lineOpts).Fraction;
        }
        catch { }
        return (f10, f19, f24);
    }

    private void FlushOpeningRouteSnapshot()
    {
        try
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            Directory.CreateDirectory(logDir);
            string outPath = Path.Combine(logDir, "opening_routes_snapshot.json");
            var payload = new
            {
                total_opening_routes = _openingRouteTracker.TotalOpeningRoutesCreated,
                closed_routes_count = _openingRouteTracker.ClosedRoutes.Count,
                active_open_routes = _openingRouteTracker.ActiveOpenRoutes,
                accounting_residue = _openingRouteTracker.ComputeAccountingResidue(),
                post_opening_repaths = _openingRouteTracker.PostOpeningRepathCounts,
                unique_midround_repaths = _openingRouteTracker.UniqueMidroundRepaths,
                unique_recovery_repaths = _openingRouteTracker.UniqueRecoveryRepaths,
                unique_tactical_rotations = _openingRouteTracker.UniqueTacticalRotations,
                repeated_event_duplicates = _openingRouteTracker.RepeatedEventDuplicates,
                repaths_by_player_round = _openingRouteTracker.RepathsByPlayerRound.ToDictionary(kv => $"{kv.Key.RoundId}:{kv.Key.PlayerSlot}", kv => kv.Value),
                routes = _openingRouteTracker.ClosedRoutes,
            };
            File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
            _openingRoutePlanner.FlushJsonl(Path.Combine(logDir, $"shadow_route_suggestions_{GetLegacyJsonlSessionId()}.jsonl"));
            _openingCanaryGuard.FlushJsonl(Path.Combine(logDir, "opening_canary_telemetry.jsonl"));
            File.WriteAllText(
                Path.Combine(logDir, "opening_canary_transition_events.json"),
                System.Text.Json.JsonSerializer.Serialize(_openingCanaryGuard.GetTransitionEvents(), CsBotJsonOptions.Indented));
            _openingCanaryGuard.LeaseManager.FlushAuthorityArtifacts(logDir);
        }
        catch { }
    }
}
