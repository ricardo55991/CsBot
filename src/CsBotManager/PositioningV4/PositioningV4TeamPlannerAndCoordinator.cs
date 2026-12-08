using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CsBotManager.PositioningV4;

public sealed record FreezeBotInput(
    int Slot,
    string Role,
    bool IsCarrier,
    bool IsAlive,
    bool PlantIntent,
    bool C4AndObjectiveOk,
    float X, float Y, float Z);

public sealed record TeamSpotInput(
    string SpotId,
    CanonicalSector CanonSector,
    bool SupportCompat,
    bool LurkCompat,
    float X, float Y, float Z);

public sealed record PositioningV4TeamPlan(
    string PlanId,
    string PlanHash,
    string PairHash,
    string FreezeSnapshotHash,
    int RoundId,
    string PlannedBombsite,
    string Intent,
    int SlotA,
    string RoleA,
    PositioningV4GlobalRoute RouteA,
    int SlotB,
    string RoleB,
    PositioningV4GlobalRoute RouteB,
    SynchronizationSchedule SyncSchedule);

public sealed class PositioningV4BotRuntimeState
{
    public int BotSlot { get; init; }
    public string Role { get; init; } = string.Empty;
    public PositioningV4GlobalRoute Route { get; init; } = null!;
    public PositioningV4ExecutionPhase Phase { get; set; } = PositioningV4ExecutionPhase.OPENING_TRANSIT;
    public int WaypointIndex { get; set; }
    public int NavAreaIndex { get; set; }
    public float LastX { get; set; }
    public float LastY { get; set; }
    public float LastZ { get; set; }
    public double TraveledDistanceU { get; set; }
    public int StagingArrivedTick { get; set; } = -1;
    public int ReadyDwellStartTick { get; set; } = -1;
    public bool ReachedFinalSpot { get; set; }
    public bool HoldingCorridorToken { get; set; }
    public string ActiveChokeFrontierId { get; set; } = string.Empty;
    public PositioningV4WeaponState LastWeaponState { get; set; } = PositioningV4WeaponState.PRIMARY_REQUIRED;
    public PositioningV4WeaponReadinessState LastWeaponReadinessState { get; set; } = PositioningV4WeaponReadinessState.WEAPON_STATE_UNKNOWN;
    public bool LastPrimaryReady { get; set; }
    public int WeaponBoundaryHoldStartTick { get; set; } = -1;
    public int LastTraceTick { get; set; } = -9999;
    public string LastTracedWeapon { get; set; } = string.Empty;
    public PositioningV4ExecutionPhase LastTracedPhase { get; set; } = PositioningV4ExecutionPhase.UTILITY_RESTORED;
    public int ActiveRecoveryUntilTick { get; set; } = -1;
    public float ActiveRecoveryX { get; set; }
    public float ActiveRecoveryY { get; set; }
    public float ActiveRecoveryZ { get; set; }
    public string ActiveRecoveryStrategy { get; set; } = "NONE";
}

public sealed record V4BotTickCommand(
    int BotSlot,
    bool V4Controlling,
    PositioningV4ExecutionPhase Phase,
    bool HoldStop,
    float TargetX, float TargetY, float TargetZ,
    bool AllowKnife,
    bool RequirePrimarySwitch,
    string Reason,
    bool RequestStepUpJump = false,
    bool DisableInternalNavSteerFallback = false);

/// <summary>
/// Fase 2: Planejador tatico conjunto no freeze time para 2 bots TR (SUPPORT/LURK apenas;
/// ENTRY e BOMB_CARRIER estritamente bloqueados).
/// </summary>
public sealed class PositioningV4TeamPlanner
{
    private readonly PositioningV4GlobalRouteCertifier _certifier;
    private readonly PositioningV4SynchronizationController _sync;

    public PositioningV4TeamPlanner(
        PositioningV4GlobalRouteCertifier certifier,
        PositioningV4SynchronizationController sync)
    {
        _certifier = certifier;
        _sync = sync;
    }

    public PositioningV4TeamPlan? BuildFreezeTimePlan(
        NavMeshGraph nav,
        int roundId,
        string plannedBombsite,
        string freezeSnapshotHash,
        IReadOnlyList<FreezeBotInput> bots,
        IReadOnlyList<TeamSpotInput> authoritativeSpots,
        bool v4FlagsEnabled)
    {
        if (!v4FlagsEnabled || nav == null) return null;
        string site = string.Equals(plannedBombsite, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";

        var eligible = bots.Where(b =>
            b.IsAlive && !b.IsCarrier && !b.PlantIntent && b.C4AndObjectiveOk
            && (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase)
                || string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase))).ToList();
        if (eligible.Count < 2) return null;

        PositioningV4TeamPlan? best = null;
        double bestScore = double.NegativeInfinity;

        for (int i = 0; i < eligible.Count; i++)
        {
            for (int j = i + 1; j < eligible.Count; j++)
            {
                var bA = eligible[i];
                var bB = eligible[j];

                foreach (var sA in authoritativeSpots)
                {
                    if (!(string.Equals(bA.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? sA.SupportCompat : sA.LurkCompat)) continue;
                    foreach (var sB in authoritativeSpots)
                    {
                        if (string.Equals(sA.SpotId, sB.SpotId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!(string.Equals(bB.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? sB.SupportCompat : sB.LurkCompat)) continue;

                        string intent = InferIntent(site, sA.CanonSector, sB.CanonSector);
                        if (intent == "DEFAULT_SPREAD") continue;

                        var rA = _certifier.BuildAndCertify(nav, bA.X, bA.Y, bA.Z, sA.SpotId, sA.CanonSector, sA.X, sA.Y, sA.Z, intent, v4FlagsEnabled, bA.Slot);
                        if (!rA.Certified) continue;
                        var rB = _certifier.BuildAndCertify(nav, bB.X, bB.Y, bB.Z, sB.SpotId, sB.CanonSector, sB.X, sB.Y, sB.Z, intent, v4FlagsEnabled, bB.Slot);
                        if (!rB.Certified) continue;

                        var sched = _sync.ComputeSchedule(rA, rB);
                        if (!sched.Valid) continue;

                        double intentBonus = (intent == "A_EXECUTE" || intent == "B_EXECUTE") ? 4000.0
                            : (intent == "A_SPLIT" || intent == "B_SPLIT") ? 2000.0 : 0.0;
                        var orderedSpots = new[] { sA.SpotId, sB.SpotId }.OrderBy(x => x).ToArray();
                        string pairId = $"{orderedSpots[0]}__{orderedSpots[1]}";
                        double rotBonus = ((roundId + Math.Abs(pairId.GetHashCode())) % 3) * 150.0;
                        double score = intentBonus + rotBonus - sched.PredictedArrivalSkewMs - 0.05 * (rA.TotalP95Ms + rB.TotalP95Ms);

                        if (score > bestScore)
                        {
                            bestScore = score;
                            string pairHash = Sha256Hex($"{intent}|{pairId}");
                            string planId = $"v4_r{roundId}_{intent}_s{bA.Slot}_{bB.Slot}";
                            string planHash = Sha256Hex($"{freezeSnapshotHash}|{pairHash}|{rA.GlobalRouteHash}|{rB.GlobalRouteHash}|{sched.HoldAMs}|{sched.HoldBMs}");
                            best = new PositioningV4TeamPlan(
                                planId, planHash, pairHash, freezeSnapshotHash,
                                roundId, site, intent, bA.Slot, bA.Role, rA, bB.Slot, bB.Role, rB, sched);
                        }
                    }
                }
            }
        }
        return best;
    }

    private static string InferIntent(string site, CanonicalSector a, CanonicalSector b)
    {
        if (site == "A")
            return (a == CanonicalSector.A && b == CanonicalSector.A) ? "A_EXECUTE"
                 : ((a == CanonicalSector.A && b == CanonicalSector.Mid) || (a == CanonicalSector.Mid && b == CanonicalSector.A)) ? "A_SPLIT"
                 : (a == CanonicalSector.Mid && b == CanonicalSector.Mid) ? "MID_CONTROL_TO_A" : "DEFAULT_SPREAD";
        if (site == "B")
            return (a == CanonicalSector.B && b == CanonicalSector.B) ? "B_EXECUTE"
                 : ((a == CanonicalSector.B && b == CanonicalSector.Mid) || (a == CanonicalSector.Mid && b == CanonicalSector.B)) ? "B_SPLIT"
                 : (a == CanonicalSector.Mid && b == CanonicalSector.Mid) ? "MID_CONTROL_TO_B" : "DEFAULT_SPREAD";
        return "DEFAULT_SPREAD";
    }

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}

/// <summary>
/// Telemetria estruturada JSONL/Summary para validacao live (Smoke5 / Diagnostic20 / Canary30 / Validation60).
/// Mantem AIM_QUALITY_NOT_INSTRUMENTED explicitamente.
/// </summary>
public sealed class PositioningV4TelemetryLogger
{
    private readonly string _logDir;
    private readonly List<object> _events = new();
    public int PlansCommitted { get; set; }
    public int PlansCompleted { get; set; }
    public int PlansCancelled { get; set; }
    public int HandoffsV4ToV3Approved { get; set; }
    public int KnifeAtRiskViolations { get; set; }
    public int SimultaneousChokeViolations { get; set; }
    public int UnrecoveredStuckCount { get; set; }
    public int FallbackRestorations { get; set; }
    public int SuppressedWeaponWritesCount { get; set; }
    public int TickTraceRecordsWritten { get; set; }
    public Dictionary<string, int> IntentsCommitted { get; } = new(StringComparer.OrdinalIgnoreCase);

    public PositioningV4TelemetryLogger(string logDir)
    {
        _logDir = logDir;
    }

    public void RecordTickTrace(object traceRecord)
    {
        TickTraceRecordsWritten++;
        try
        {
            Directory.CreateDirectory(_logDir);
            File.AppendAllText(Path.Combine(_logDir, "positioning_v4_tick_trace.jsonl"),
                JsonSerializer.Serialize(traceRecord) + "\n");
        }
        catch { }
    }

    public void RecordEvent(string eventType, int roundId, int tick, object details)
    {
        var ev = new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            event_type = eventType,
            round_id = roundId,
            tick,
            aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
            details,
        };
        _events.Add(ev);
        try
        {
            Directory.CreateDirectory(_logDir);
            File.AppendAllText(Path.Combine(_logDir, "positioning_v4_full_route_events.jsonl"),
                JsonSerializer.Serialize(ev) + "\n");
        }
        catch { }
    }

    public void PersistSummary(int activeLeasesRemaining, int activeCorridorTokensRemaining)
    {
        try
        {
            Directory.CreateDirectory(_logDir);
            var summary = new
            {
                schema_version = "2b12_r1_v4_runtime_telemetry_summary_v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                plans_committed = PlansCommitted,
                plans_completed = PlansCompleted,
                plans_cancelled = PlansCancelled,
                handoffs_v4_to_v3_approved = HandoffsV4ToV3Approved,
                intents_committed = IntentsCommitted,
                knife_at_risk_violations = KnifeAtRiskViolations,
                simultaneous_choke_violations = SimultaneousChokeViolations,
                unrecovered_stuck_count = UnrecoveredStuckCount,
                fallback_restorations = FallbackRestorations,
                suppressed_weapon_writes_count = SuppressedWeaponWritesCount,
                tick_trace_records_written = TickTraceRecordsWritten,
                active_leases_remaining = activeLeasesRemaining,
                active_corridor_tokens_remaining = activeCorridorTokensRemaining,
                total_events = _events.Count,
            };
            File.WriteAllText(Path.Combine(_logDir, "positioning_v4_full_route_summary.json"),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        catch { }
    }
}

/// <summary>
/// Coordenador atomico de execucao full-route V4 (Fases 1-10 + Override E2 + Corridor Token + Fail-Closed).
/// Utility AI nunca navega os 2 bots V4 enquanto ativos; e restaurada imediatamente no cancelamento/conclusao.
/// </summary>
public sealed class PositioningV4AtomicExecutionCoordinator
{
    public PositioningV4FeatureFlags Flags { get; }
    public PositioningV4PhysicallyCertifiedPortalOverride PortalOverride { get; }
    public PositioningV4GlobalRouteCertifier RouteCertifier { get; }
    public PositioningV4WeaponPolicyController WeaponPolicy { get; }
    public PositioningV4WeaponAuthorityLease WeaponAuthority { get; }
    public PositioningV4NativeLocomotionSuppressionLease NativeSuppressionLease { get; }
    public PositioningV4WeaponReadinessFsm WeaponReadinessFsm { get; }
    public PositioningV4CorridorSteeringController CorridorSteering { get; }
    public PositioningV4StuckAndRecoveryController StuckController { get; }
    public PositioningV4SynchronizationController SyncController { get; }
    public PositioningV4ToV3Handoff HandoffGate { get; }
    public PositioningV4TeamPlanner Planner { get; }
    public PositioningV4TelemetryLogger? Telemetry { get; }

    public PositioningV4TeamPlan? ActivePlan { get; private set; }
    public PositioningV4TeamExecutionLifecycle? Lifecycle { get; private set; }
    public PositioningV4BotRuntimeState? BotA { get; private set; }
    public PositioningV4BotRuntimeState? BotB { get; private set; }

    private readonly HashSet<int> _leasedSlots = new();
    private readonly HashSet<string> _activeReservations = new(StringComparer.OrdinalIgnoreCase);

    public bool IsActive => Flags.IsFullRouteTrTwoBotActive && ActivePlan != null && Lifecycle != null && Lifecycle.IsActive;
    public int ActiveLeaseCount => _leasedSlots.Count;
    public int ActiveReservationCount => _activeReservations.Count;
    public int ActiveCorridorTokenCount => PortalOverride.ActiveTokenCount;

    public PositioningV4AtomicExecutionCoordinator(
        PositioningV4FeatureFlags flags,
        string? logDir = null,
        string? navMeshSha256 = null,
        string? probeDigest = null)
    {
        Flags = flags;
        PortalOverride = new PositioningV4PhysicallyCertifiedPortalOverride(navMeshSha256, probeDigest);
        RouteCertifier = new PositioningV4GlobalRouteCertifier(PortalOverride, navMeshSha256, probeDigest);
        WeaponPolicy = new PositioningV4WeaponPolicyController();
        WeaponAuthority = new PositioningV4WeaponAuthorityLease();
        NativeSuppressionLease = new PositioningV4NativeLocomotionSuppressionLease();
        WeaponReadinessFsm = new PositioningV4WeaponReadinessFsm();
        CorridorSteering = new PositioningV4CorridorSteeringController(PortalOverride);
        StuckController = new PositioningV4StuckAndRecoveryController();
        SyncController = new PositioningV4SynchronizationController();
        HandoffGate = new PositioningV4ToV3Handoff();
        Planner = new PositioningV4TeamPlanner(RouteCertifier, SyncController);
        if (!string.IsNullOrWhiteSpace(logDir))
            Telemetry = new PositioningV4TelemetryLogger(logDir);
    }

    public bool IsSlotControlledByV4(int botSlot) => IsActive && _leasedSlots.Contains(botSlot);

    public bool IsNativeLocomotionSuppressionActiveForSlot(int botSlot) =>
        IsActive && _leasedSlots.Contains(botSlot) && NativeSuppressionLease.IsActiveForSlot(botSlot);

    public bool IsWeaponAuthorityActiveForSlot(int botSlot) => IsActive && WeaponAuthority.IsExclusiveOwner(botSlot);

    public bool TryAuthorizeExternalWeaponWriter(int botSlot, string writerId, bool isCombatEmergency, int tick)
    {
        if (!IsActive || !WeaponAuthority.IsExclusiveOwner(botSlot))
            return true;
        bool allowed = WeaponAuthority.TryAuthorizeExternalWriter(botSlot, writerId, isCombatEmergency, tick);
        if (!allowed && Telemetry != null)
        {
            Telemetry.SuppressedWeaponWritesCount++;
        }
        return allowed;
    }

    /// <summary>
    /// Commit atomico no freeze time (Fase 8): commita identidade, ownership e leases V4 sem reservar spot V3 cedo.
    /// </summary>
    public bool TryCommitFreezePlan(PositioningV4TeamPlan plan, int tick)
    {
        if (!Flags.IsFullRouteTrTwoBotActive || plan == null) return false;
        if (IsActive) return false; // zero overlap de planos no mesmo round
        if (plan.SlotA == plan.SlotB || plan.RouteA.SpotId == plan.RouteB.SpotId) return false;

        try
        {
            _leasedSlots.Clear();
            _activeReservations.Clear();
            PortalOverride.ReleaseAllTokens();
            WeaponAuthority.AcquireForPair(plan.SlotA, plan.SlotB, tick);
            NativeSuppressionLease.AcquireForPair(plan.SlotA, plan.SlotB, tick, plan.PlanHash);
            WeaponReadinessFsm.Reset();
            StuckController.Reset();

            _leasedSlots.Add(plan.SlotA);
            _leasedSlots.Add(plan.SlotB);
            _activeReservations.Add($"STAGING:{plan.RouteA.StagingRegionId}:{plan.SlotA}");
            _activeReservations.Add($"STAGING:{plan.RouteB.StagingRegionId}:{plan.SlotB}");

            ActivePlan = plan;
            Lifecycle = new PositioningV4TeamExecutionLifecycle(plan.PlanId, plan.PlanHash, tick);
            Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.PRE_ACTIVATION_VALIDATED, "FREEZE_PLAN_STABLE", tick, "ATOMIC_COMMIT_OK");
            BotA = new PositioningV4BotRuntimeState { BotSlot = plan.SlotA, Role = plan.RoleA, Route = plan.RouteA };
            BotB = new PositioningV4BotRuntimeState { BotSlot = plan.SlotB, Role = plan.RoleB, Route = plan.RouteB };

            if (Telemetry != null)
            {
                Telemetry.PlansCommitted++;
                Telemetry.IntentsCommitted[plan.Intent] = Telemetry.IntentsCommitted.GetValueOrDefault(plan.Intent) + 1;
                Telemetry.RecordEvent("V4_PLAN_ATOMIC_COMMITTED", plan.RoundId, tick, new
                {
                    plan_id = plan.PlanId,
                    plan_hash = plan.PlanHash,
                    intent = plan.Intent,
                    bombsite = plan.PlannedBombsite,
                    slot_a = plan.SlotA,
                    spot_a = plan.RouteA.SpotId,
                    slot_b = plan.SlotB,
                    spot_b = plan.RouteB.SpotId,
                    skew_ms = plan.SyncSchedule.PredictedArrivalSkewMs,
                    overlap_ms = plan.SyncSchedule.PredictedReadyOverlapMs,
                    uses_b_apps_choke = plan.RouteA.UsesBAppsChoke || plan.RouteB.UsesBAppsChoke,
                });
            }
            return true;
        }
        catch
        {
            CancelAndRestoreUtilityAi("ATOMIC_COMMIT_EXCEPTION", tick);
            return false;
        }
    }

    public bool TryActivateOnFreezeEnd(int tick, bool bothAlive, bool c4AndObjectiveValid)
    {
        if (!IsActive || Lifecycle == null || ActivePlan == null) return false;
        if (!bothAlive || !c4AndObjectiveValid)
        {
            CancelAndRestoreUtilityAi("PRE_ACTIVATION_REVALIDATION_FAILED", tick);
            return false;
        }
        bool ok = Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.OPENING_TRANSIT, "FREEZE_END", tick, "ACTIVATED");
        Telemetry?.RecordEvent("V4_OPENING_TRANSIT_STARTED", ActivePlan.RoundId, tick, new { plan_id = ActivePlan.PlanId, phase_hash = Lifecycle.CurrentPhaseHash });
        return ok;
    }

    public V4BotTickCommand EvaluateBotTick(
        int botSlot, int tick,
        float x, float y, float z, double speed2D,
        string activeWeapon, bool weaponDeployReady,
        bool isAlive, bool enemyVisible, bool hasContact, bool tookDamage, bool criticalSound,
        bool c4Valid, bool objectiveValid, bool plantIntent,
        double nearestTeammateDistU, double nearestTeammateSpeedUps,
        bool occupancyCleanAtHandoff = true,
        NavMeshGraph? nav = null,
        int currentNavAreaId = -1,
        uint activeWeaponHandle = 0,
        int nextPrimaryAttackTick = 0,
        bool ammoOrSecondaryValid = true,
        float velX = 0f, float velY = 0f, float velZ = 0f,
        float currentSafeTime = 0f)
    {
        if (!IsActive || Lifecycle == null || ActivePlan == null || BotA == null || BotB == null)
            return Inactive(botSlot, "V4_NOT_ACTIVE");

        var st = botSlot == BotA.BotSlot ? BotA : (botSlot == BotB.BotSlot ? BotB : null);
        if (st == null) return Inactive(botSlot, "SLOT_NOT_IN_V4_PLAN");

        // 1. Fail-closed imediato para eventos de interrupcao (Fase 10 - preservado integralmente)
        if (!isAlive) return AbortAndReturn(botSlot, "BOT_DEATH_INTERRUPTION", tick);
        if (!c4Valid) return AbortAndReturn(botSlot, "C4_REVISION_INCOMPATIBLE", tick);
        if (!objectiveValid) return AbortAndReturn(botSlot, "OBJECTIVE_REVISION_INCOMPATIBLE", tick);
        if (plantIntent) return AbortAndReturn(botSlot, "PLANT_INTENT_PREEMPT", tick);
        if (enemyVisible) return AbortAndReturn(botSlot, "ENEMY_VISIBLE_INTERRUPTION", tick);
        if (hasContact) return AbortAndReturn(botSlot, "CONTACT_INTERRUPTION", tick);
        if (tookDamage) return AbortAndReturn(botSlot, "DAMAGE_INTERRUPTION", tick);
        if (criticalSound) return AbortAndReturn(botSlot, "CRITICAL_SOUND_INTERRUPTION", tick);

        // Deslocamento observado (computado antes do check de deadline para success-before-timeout ordering)
        double stepDisp = (st.LastX == 0 && st.LastY == 0 && st.LastZ == 0)
            ? 0.0
            : Math.Sqrt((x - st.LastX) * (x - st.LastX) + (y - st.LastY) * (y - st.LastY) + (z - st.LastZ) * (z - st.LastZ));
        bool positiveProgressPrev = stepDisp >= 1.2 || speed2D >= 35.0;
        st.TraveledDistanceU += stepDisp;
        st.LastX = x; st.LastY = y; st.LastZ = z;

        // Rota da fase ativa do bot
        var phaseRoute = GetRouteForPhase(st);
        var wps = phaseRoute?.Waypoints ?? Array.Empty<PositioningV4Waypoint>();
        if (phaseRoute == null || wps.Length == 0) return AbortAndReturn(botSlot, "EMPTY_PHASE_WAYPOINTS", tick);

        // Avaliacao topologica portal-a-portal (2B.12-R3) antes do timeout (success-before-timeout ordering)
        CorridorSteeringStepResult? topo = nav != null
            ? CorridorSteering.EvaluateStep(nav, phaseRoute, st.NavAreaIndex, x, y, z, currentNavAreaId)
            : null;

        int wpIdx = Math.Clamp(st.WaypointIndex, 0, wps.Length - 1);
        var curWp = wps[wpIdx];
        double dxWp = x - curWp.X, dyWp = y - curWp.Y, dzWp = Math.Abs(z - curWp.Z);
        double dist2DWp = Math.Sqrt(dxWp * dxWp + dyWp * dyWp);

        bool transitionSatisfiedThisTick = topo != null
            ? topo.PhaseDestinationReached
            : (dist2DWp <= 96.0 && dzWp <= 80.0 && wpIdx == wps.Length - 1);

        if (Lifecycle.IsDeadlineExceededWithQuantization(
                tick, transitionSatisfiedThisTick, positiveProgressPrev || (topo?.TopologicalProgressMade ?? false),
                out string dlReason, out bool deadlineQuantUsed))
        {
            return AbortAndReturn(botSlot, dlReason, tick);
        }
        if (deadlineQuantUsed && Telemetry != null)
        {
            Telemetry.RecordEvent("V4_DEADLINE_QUANTIZATION_TICK_USED", ActivePlan.RoundId, tick, new
            {
                plan_id = ActivePlan.PlanId,
                phase = st.Phase.ToString(),
                nominal_deadline_ms = PositioningV4TeamExecutionLifecycle.GetPhaseDeadlineMs(st.Phase),
                observed_elapsed_ms = Math.Round(Lifecycle.GetPhaseElapsedMs(tick), 2),
                transition_satisfied_tick = tick,
                positive_progress_previous_tick = positiveProgressPrev,
                deadline_quantization_tick_used = true,
            });
        }

        bool inNarrowChoke = topo != null
            ? !string.IsNullOrEmpty(topo.ActiveChokeFrontierId)
            : !string.IsNullOrEmpty(curWp.ChokeFrontierId);
        string? chokeId = topo != null ? topo.ActiveChokeFrontierId : curWp.ChokeFrontierId;
        bool nextIsChoke = topo != null
            ? !string.IsNullOrEmpty(topo.NextChokeFrontierId)
            : (wpIdx < wps.Length - 1 && !string.IsNullOrEmpty(wps[wpIdx + 1].ChokeFrontierId));

        double remainingMsToRisk = 0.0;
        if (st.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT && !inNarrowChoke)
        {
            double remDistU = topo != null ? topo.RemainingDist2DToRiskU : dist2DWp;
            if (topo == null)
            {
                for (int k = wpIdx; k < wps.Length - 1; k++)
                {
                    if (!string.IsNullOrEmpty(wps[k + 1].ChokeFrontierId)) break;
                    double dkx = wps[k + 1].X - wps[k].X, dky = wps[k + 1].Y - wps[k].Y;
                    remDistU += Math.Sqrt(dkx * dkx + dky * dky);
                }
            }
            remainingMsToRisk = Math.Max(0.0, (remDistU / PositioningV4GlobalRouteCertifier.EmpiricalSpeedP50Ups) * 1000.0);
        }

        // 2. Maquina de Estados de Prontidao de Arma (2B.12-R2) + Politica V4
        int effectiveNextAtk = nav != null ? nextPrimaryAttackTick : (weaponDeployReady ? tick : tick + 32);
        uint effectiveHandle = activeWeaponHandle != 0 ? activeWeaponHandle : (uint)Math.Max(1, activeWeapon.GetHashCode());
        var fsmDec = WeaponReadinessFsm.Evaluate(new WeaponReadinessInput(
            BotSlot: botSlot,
            Tick: tick,
            Phase: st.Phase,
            InsideSafeRegion: st.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT && !inNarrowChoke,
            InsideRiskOrChoke: inNarrowChoke || st.Phase >= PositioningV4ExecutionPhase.STAGING_APPROACH,
            RemainingMsToRisk: remainingMsToRisk,
            ActiveWeapon: activeWeapon,
            ActiveWeaponHandle: effectiveHandle,
            NextPrimaryAttackTick: effectiveNextAtk,
            AmmoOrSecondaryValid: ammoOrSecondaryValid,
            CompetingWriterDetectedSinceConfirm: WeaponAuthority.ConsumeCompetingWriteFlag(botSlot),
            CombatPreempt: false));
        st.LastWeaponReadinessState = fsmDec.State;

        bool primaryReadyNow = nav != null
            ? fsmDec.PrimaryReadyConfirmed
            : PositioningV4WeaponPolicyController.IsPrimaryOrSecondaryFirearmReady(activeWeapon, weaponDeployReady);
        st.LastPrimaryReady = primaryReadyNow;

        bool allowKnifeCmd = fsmDec.AllowKnife;
        bool requirePrimaryCmd = fsmDec.ShouldEmitSwitchCommand;

        if (fsmDec.MustCancelFailClosed)
        {
            if (Telemetry != null && inNarrowChoke && PositioningV4WeaponPolicyController.IsKnife(activeWeapon))
                Telemetry.KnifeAtRiskViolations++;
            RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
                activeWeapon, effectiveHandle, effectiveNextAtk, primaryReadyNow, fsmDec.StabilityTicks,
                requirePrimaryCmd ? "PRIMARY" : (allowKnifeCmd ? "KNIFE" : "KEEP"),
                requirePrimaryCmd ? "PRIMARY_SWITCH" : "NONE",
                topo?.CurrentPortalLabel ?? "WP", topo?.ProgressReason ?? "NONE",
                "NONE", false, "NONE", phaseRoute.DeadlineMs, forceWrite: true);
            return AbortAndReturn(botSlot, fsmDec.Reason, tick);
        }

        // Avancar indice topologico (ou waypoint legado) sem entrar em choke sem arma primaria confirmada
        bool topoProgressed = false;
        string topoReason = topo?.ProgressReason ?? "HOLD_CURRENT";
        if (topo != null)
        {
            if (topo.NextAreaIndex > st.NavAreaIndex)
            {
                if (nextIsChoke && !primaryReadyNow)
                {
                    if (st.WeaponBoundaryHoldStartTick < 0) st.WeaponBoundaryHoldStartTick = tick;
                    double waitMs = (tick - st.WeaponBoundaryHoldStartTick) * (1000.0 / 64.0);
                    if (waitMs > 1800.0)
                        return AbortAndReturn(botSlot, "WEAPON_PRIMARY_NOT_READY_BEFORE_CHOKE_DEADLINE", tick);
                    return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, topo.SteerX, topo.SteerY, topo.SteerZ,
                        AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "HOLD_BEFORE_CHOKE_FOR_PRIMARY_WEAPON");
                }
                st.WeaponBoundaryHoldStartTick = -1;
                st.NavAreaIndex = topo.NextAreaIndex;
                topoProgressed = topo.TopologicalProgressMade;
            }
        }
        else if (wpIdx < wps.Length - 1 && dist2DWp <= 68.0 && dzWp <= 72.0)
        {
            if (nextIsChoke && !primaryReadyNow)
            {
                if (st.WeaponBoundaryHoldStartTick < 0) st.WeaponBoundaryHoldStartTick = tick;
                double waitMs = (tick - st.WeaponBoundaryHoldStartTick) * (1000.0 / 64.0);
                if (waitMs > 1800.0)
                    return AbortAndReturn(botSlot, "WEAPON_PRIMARY_NOT_READY_BEFORE_CHOKE_DEADLINE", tick);
                return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, curWp.X, curWp.Y, curWp.Z,
                    AllowKnife: false, RequirePrimarySwitch: true, Reason: "HOLD_BEFORE_CHOKE_FOR_PRIMARY_WEAPON");
            }
            st.WeaponBoundaryHoldStartTick = -1;
            st.WaypointIndex = ++wpIdx;
            curWp = wps[wpIdx];
            topoProgressed = true;
            topoReason = "LEGACY_WAYPOINT_REACHED";
        }

        // 3. Corridor Token exclusivo no gargalo B Apps (Item 5)
        float tgtX = topo != null ? topo.SteerX : curWp.X;
        float tgtY = topo != null ? topo.SteerY : curWp.Y;
        float tgtZ = topo != null ? topo.SteerZ : curWp.Z;

        if (inNarrowChoke && chokeId != null)
        {
            if (!PortalOverride.TryAcquireCorridorToken(chokeId, botSlot, tick))
            {
                return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                    AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "WAIT_FOR_B_APPS_CORRIDOR_TOKEN");
            }
            st.HoldingCorridorToken = true;
            st.ActiveChokeFrontierId = chokeId;
        }
        else if (st.HoldingCorridorToken && !string.IsNullOrEmpty(st.ActiveChokeFrontierId))
        {
            PortalOverride.ReleaseCorridorToken(st.ActiveChokeFrontierId, botSlot);
            st.HoldingCorridorToken = false;
            st.ActiveChokeFrontierId = string.Empty;
        }

        // 4. Transicoes de fase
        bool reachedPhaseEnd = topo != null
            ? topo.PhaseDestinationReached
            : (dist2DWp <= 96.0 && dzWp <= 80.0 && wpIdx == wps.Length - 1);

        if (reachedPhaseEnd)
        {
            if (st.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT)
            {
                if (!primaryReadyNow)
                {
                    if (st.WeaponBoundaryHoldStartTick < 0) st.WeaponBoundaryHoldStartTick = tick;
                    double waitMs = (tick - st.WeaponBoundaryHoldStartTick) * (1000.0 / 64.0);
                    if (waitMs > 1800.0)
                        return AbortAndReturn(botSlot, "WEAPON_PRIMARY_NOT_READY_BEFORE_STAGING_DEADLINE", tick);
                    return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                        AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "HOLD_BEFORE_STAGING_FOR_PRIMARY_WEAPON");
                }
                st.WeaponBoundaryHoldStartTick = -1;
                st.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
                st.WaypointIndex = 0;
                st.NavAreaIndex = 0;
                if (Lifecycle.CurrentPhase == PositioningV4ExecutionPhase.OPENING_TRANSIT)
                    Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.STAGING_APPROACH, "OPENING_CHECKPOINT_REACHED", tick);
            }
            else if (st.Phase == PositioningV4ExecutionPhase.STAGING_APPROACH)
            {
                st.Phase = PositioningV4ExecutionPhase.STAGING_READY;
                st.StagingArrivedTick = tick;
                if (BotA.Phase == PositioningV4ExecutionPhase.STAGING_READY && BotB.Phase == PositioningV4ExecutionPhase.STAGING_READY)
                {
                    var ho = HandoffGate.EvaluateFreshHandoff(new V4ToV3HandoffInput(
                        BotAInStagingReady: true,
                        BotBInStagingReady: true,
                        BotAPrimaryReady: BotA.LastPrimaryReady,
                        BotBPrimaryReady: BotB.LastPrimaryReady,
                        FreshRoutesRecertified: true,
                        C4AndObjectiveValid: c4Valid && objectiveValid,
                        OccupancyClean: occupancyCleanAtHandoff,
                        ReservationsAvailable: true,
                        BotAFinalV3P95Ms: BotA.Route.FinalV3Route!.DurationP95Ms,
                        BotBFinalV3P95Ms: BotB.Route.FinalV3Route!.DurationP95Ms,
                        PredictedArrivalSkewMs: ActivePlan.SyncSchedule.PredictedArrivalSkewMs,
                        PredictedReadyOverlapMs: ActivePlan.SyncSchedule.PredictedReadyOverlapMs));
                    if (!ho.Approved)
                        return AbortAndReturn(botSlot, ho.Reason, tick);

                    _activeReservations.Add($"FINAL_V3:{BotA.Route.SpotId}:{BotA.BotSlot}");
                    _activeReservations.Add($"FINAL_V3:{BotB.Route.SpotId}:{BotB.BotSlot}");
                    Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.SYNCHRONIZED_RELEASE, "BOTH_STAGING_READY", tick);
                    Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, "ATOMIC_V4_TO_V3_HANDOFF", tick);
                    var transfer = NativeSuppressionLease.CommitAtomicHandoffToV3(
                        BotA.BotSlot, BotB.BotSlot, tick,
                        v3RouteCertified: BotA.Route.FinalV3Route != null && BotB.Route.FinalV3Route != null,
                        v3ReservationsCommitted: true);
                    BotA.Phase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3; BotA.WaypointIndex = 0; BotA.NavAreaIndex = 0;
                    BotB.Phase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3; BotB.WaypointIndex = 0; BotB.NavAreaIndex = 0;
                    if (Telemetry != null)
                    {
                        Telemetry.HandoffsV4ToV3Approved++;
                        Telemetry.RecordEvent("V4_TO_V3_HANDOFF_APPROVED", ActivePlan.RoundId, tick, new
                        {
                            plan_id = ActivePlan.PlanId,
                            ownership_gap_ticks = transfer.OwnershipGapTicks,
                            dual_owner_ticks = transfer.DualOwnerTicks,
                            v3_route_certified = transfer.V3RouteCertified,
                            v3_reservations_committed = transfer.V3ReservationsCommitted,
                            v4_suppression_lease_released = transfer.V4SuppressionLeaseReleased,
                        });
                    }
                }
                else
                {
                    return new V4BotTickCommand(botSlot, true, PositioningV4ExecutionPhase.STAGING_READY, HoldStop: true,
                        tgtX, tgtY, tgtZ, AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "STAGING_SAFE_HOLD_FOR_PARTNER");
                }
            }
            else if (st.Phase == PositioningV4ExecutionPhase.FINAL_APPROACH_V3)
            {
                if (st.ReadyDwellStartTick < 0) st.ReadyDwellStartTick = tick;
                double dwellMs = (tick - st.ReadyDwellStartTick) * (1000.0 / 64.0);
                if (dwellMs >= PositioningV4TeamExecutionLifecycle.ReadyDwellMs)
                {
                    st.Phase = PositioningV4ExecutionPhase.READY_ON_SPOT;
                    st.ReachedFinalSpot = true;
                    if (BotA.ReachedFinalSpot && BotB.ReachedFinalSpot)
                    {
                        CompletePlanCleanly(tick);
                        return Inactive(botSlot, "V4_PLAN_COMPLETED");
                    }
                }
                return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                    AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "V3_FINAL_DWELL");
            }
        }

        // 5. Stuck & Body-Block Detector (Fase 6 + 2B.12-R2 zero falso stuck em progresso topologico)
        bool commandingMove = st.Phase != PositioningV4ExecutionPhase.STAGING_READY && st.Phase != PositioningV4ExecutionPhase.READY_ON_SPOT;
        var stDec = StuckController.Evaluate(new StuckEvaluationInput(
            botSlot, tick, st.Phase, stepDisp, stepDisp, speed2D, commandingMove,
            nearestTeammateDistU, nearestTeammateSpeedUps, inNarrowChoke,
            TopologicalProgressMade: topoProgressed,
            PosX: x, PosY: y));
        if (stDec.MustCancelFailClosed)
        {
            if (Telemetry != null) Telemetry.UnrecoveredStuckCount++;
            RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
                activeWeapon, effectiveHandle, effectiveNextAtk, primaryReadyNow, fsmDec.StabilityTicks,
                "KEEP", "NONE", topo?.CurrentPortalLabel ?? "WP", topoReason,
                stDec.Classification.ToString(), false, "CANCEL_FAIL_CLOSED", phaseRoute.DeadlineMs, forceWrite: true);
            return AbortAndReturn(botSlot, stDec.Reason, tick);
        }
        if (stDec.ShouldYieldForBodyBlock)
        {
            return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: stDec.Reason);
        }

        // 6. Recovery Topologico Ordenado com persistencia bounded (24 ticks = 375ms) fora de choke
        // 2B.12-R7 (Reparo 1/1): usar stepDisp real (deslocamento fisico observado) em vez de speed2D injetado por Teleport,
        // e autorizar step-up (guardado por |vz|<40 em ApplyIsolatedMoveTo) durante recovery bounded fora de choke!
        bool stepUpJump = (topo?.PermissibleStepAhead ?? false) && !inNarrowChoke && stepDisp < 2.2;
        string recNodeStr = "NONE";
        if (stDec.ShouldAttemptBoundedRecovery && !inNarrowChoke)
        {
            if (nav != null)
            {
                var recNode = CorridorSteering.SelectTopologicalRecoveryNode(nav, phaseRoute, st.NavAreaIndex, StuckController.GetPhaseRecoveries(botSlot, st.Phase));
                if (recNode.Valid && !recNode.BehindCompletedPortal)
                {
                    st.ActiveRecoveryX = recNode.TargetX;
                    st.ActiveRecoveryY = recNode.TargetY;
                    st.ActiveRecoveryZ = recNode.TargetZ;
                    st.ActiveRecoveryUntilTick = tick + 24;
                    st.ActiveRecoveryStrategy = $"{recNode.NodeStrategy}:area_{recNode.TargetAreaId}";
                }
            }
            else if (wpIdx < wps.Length - 1 && dist2DWp < 145.0 && string.IsNullOrEmpty(wps[wpIdx + 1].ChokeFrontierId))
            {
                st.WaypointIndex = ++wpIdx;
                recNodeStr = $"LEGACY_WP_{wpIdx}";
            }
            stepUpJump = true;
        }
        bool inActiveRecovery = st.ActiveRecoveryUntilTick >= tick && !inNarrowChoke;
        if (inActiveRecovery)
        {
            tgtX = st.ActiveRecoveryX;
            tgtY = st.ActiveRecoveryY;
            tgtZ = st.ActiveRecoveryZ;
            recNodeStr = st.ActiveRecoveryStrategy;
            stepUpJump = true;
        }

        RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
            activeWeapon, effectiveHandle, effectiveNextAtk, primaryReadyNow, fsmDec.StabilityTicks,
            requirePrimaryCmd ? "PRIMARY" : (allowKnifeCmd ? "KNIFE" : "KEEP"),
            requirePrimaryCmd ? "PRIMARY_SWITCH" : (allowKnifeCmd ? "KNIFE_ALLOWED" : "NONE"),
            topo?.CurrentPortalLabel ?? $"WP_{st.WaypointIndex}", topoReason,
            stDec.Classification.ToString(), stDec.ShouldAttemptBoundedRecovery, recNodeStr, phaseRoute.DeadlineMs,
            forceWrite: topoProgressed || stDec.ShouldAttemptBoundedRecovery || requirePrimaryCmd,
            currentSafeTime: currentSafeTime,
            tgtX: tgtX, tgtY: tgtY,
            enemyVisible: enemyVisible, tookDamage: tookDamage);

        return new V4BotTickCommand(
            botSlot, V4Controlling: true, st.Phase, HoldStop: false,
            tgtX, tgtY, tgtZ,
            AllowKnife: allowKnifeCmd,
            RequirePrimarySwitch: requirePrimaryCmd,
            Reason: $"V4_{st.Phase}",
            RequestStepUpJump: stepUpJump,
            // 2B.12-R6: Manter useInternalNavSteerFallback=true em OPENING_TRANSIT (evita corrimao X=1139.1 no T-Spawn);
            // restringir DisableInternalNavSteerFallback=true a STAGING_APPROACH / gargalos estreitos certificados!
            DisableInternalNavSteerFallback: st.Phase != PositioningV4ExecutionPhase.OPENING_TRANSIT
                && !inActiveRecovery && topo != null && topo.CertifiedPortalTraversalValid);
    }

    private void RecordV4TickTraceIfNeeded(
        PositioningV4BotRuntimeState st, int tick,
        float x, float y, float z, float vx, float vy, float vz,
        int currentNavAreaId, string activeWeapon, uint activeWeaponHandle,
        int nextPrimaryAttackTick, bool deployReady, int stabilityTicks,
        string requestedWeapon, string weaponCommand,
        string currentPortal, string topoReason,
        string stuckClass, bool recoveryAttempt, string recoveryNode,
        double phaseDeadlineMs, bool forceWrite,
        float currentSafeTime = 0f, float tgtX = 0f, float tgtY = 0f,
        bool enemyVisible = false, bool tookDamage = false)
    {
        if (Telemetry == null || ActivePlan == null) return;
        bool changed = st.LastTracedPhase != st.Phase || !string.Equals(st.LastTracedWeapon, activeWeapon, StringComparison.OrdinalIgnoreCase);
        if (!forceWrite && !changed && (tick - st.LastTraceTick) < 8) return;

        st.LastTraceTick = tick;
        st.LastTracedPhase = st.Phase;
        st.LastTracedWeapon = activeWeapon;

        double reqDx = tgtX - x, reqDy = tgtY - y;
        double reqLen = Math.Sqrt(reqDx * reqDx + reqDy * reqDy);
        double obsLen = Math.Sqrt(vx * vx + vy * vy);
        double angDiffDeg = 0.0;
        if (reqLen > 1.0 && obsLen > 10.0)
        {
            double dot = Math.Clamp(((reqDx / reqLen) * (vx / obsLen)) + ((reqDy / reqLen) * (vy / obsLen)), -1.0, 1.0);
            angDiffDeg = Math.Round(Math.Acos(dot) * (180.0 / Math.PI), 1);
        }

        Telemetry.RecordTickTrace(new
        {
            round_id = ActivePlan.RoundId,
            plan_id = ActivePlan.PlanId,
            plan_hash = ActivePlan.PlanHash,
            bot_slot = st.BotSlot,
            tick,
            active_weapon = activeWeapon,
            active_weapon_handle = activeWeaponHandle,
            requested_weapon = requestedWeapon,
            weapon_writer = "V4_WEAPON_READINESS_FSM",
            weapon_command = weaponCommand,
            NextPrimaryAttackTick = nextPrimaryAttackTick,
            deploy_ready = deployReady,
            weapon_ready_stability_ticks = stabilityTicks,
            current_position = new[] { MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1) },
            velocity = new[] { MathF.Round(vx, 1), MathF.Round(vy, 1), MathF.Round(vz, 1) },
            v4_requested_dir = reqLen > 1.0 ? new[] { Math.Round(reqDx / reqLen, 3), Math.Round(reqDy / reqLen, 3) } : new[] { 0.0, 0.0 },
            angular_disagreement_deg = angDiffDeg,
            current_nav_area = currentNavAreaId,
            current_portal = currentPortal,
            waypoint_index = st.NavAreaIndex,
            topological_progress_reason = topoReason,
            stuck_classification = stuckClass,
            recovery_attempt = recoveryAttempt,
            recovery_node = recoveryNode,
            phase = st.Phase.ToString(),
            phase_deadline = phaseDeadlineMs,
            movement_authority_owner = "POSITIONING_V4_FULL_ROUTE",
            weapon_authority_owner = WeaponAuthority.IsExclusiveOwner(st.BotSlot) ? "POSITIONING_V4_WEAPON_AUTHORITY_LEASE" : "NONE",
            safetime_owner = NativeSuppressionLease.GetSafeTimeOwner(st.BotSlot),
            safetime_value = MathF.Round(currentSafeTime, 2),
            native_suppression_active = IsNativeLocomotionSuppressionActiveForSlot(st.BotSlot),
            enemy_visible = enemyVisible,
            took_damage = tookDamage,
        });
    }

    public void OnRoundEndOrUnload(int tick, string reason = "ROUND_END_CLEANUP")
    {
        if (IsActive || _leasedSlots.Count > 0 || _activeReservations.Count > 0 || PortalOverride.ActiveTokenCount > 0)
        {
            CancelAndRestoreUtilityAi(reason, tick);
        }
        Telemetry?.PersistSummary(_leasedSlots.Count, PortalOverride.ActiveTokenCount);
    }

    public PositioningV4ExecutionCancellation? CancelAndRestoreUtilityAi(string reason, int tick)
    {
        int roundId = ActivePlan?.RoundId ?? 0;
        string planId = ActivePlan?.PlanId ?? string.Empty;
        var cancel = Lifecycle?.CancelFailClosed(reason, tick, collectiveAbort: true);
        _leasedSlots.Clear();
        _activeReservations.Clear();
        PortalOverride.ReleaseAllTokens();
        WeaponAuthority.ReleaseAll(tick);
        NativeSuppressionLease.ReleaseAll(tick, reason);
        WeaponReadinessFsm.Reset();
        StuckController.Reset();
        Lifecycle?.MarkUtilityRestored(tick, reason);
        if (Telemetry != null && !string.IsNullOrEmpty(planId))
        {
            Telemetry.PlansCancelled++;
            Telemetry.FallbackRestorations++;
            Telemetry.RecordEvent("V4_PLAN_CANCELLED_UTILITY_RESTORED", roundId, tick, new { plan_id = planId, reason, cleanup_completed = true, suppression_leases_remaining = NativeSuppressionLease.ActiveLeaseCount });
            Telemetry.PersistSummary(_leasedSlots.Count, PortalOverride.ActiveTokenCount);
        }
        ActivePlan = null;
        BotA = null;
        BotB = null;
        return cancel;
    }

    private void CompletePlanCleanly(int tick)
    {
        int roundId = ActivePlan?.RoundId ?? 0;
        string planId = ActivePlan?.PlanId ?? string.Empty;
        Lifecycle?.TryTransitionTo(PositioningV4ExecutionPhase.READY_ON_SPOT, "BOTH_READY", tick);
        Lifecycle?.TryTransitionTo(PositioningV4ExecutionPhase.PLAN_COMPLETED, "PLAN_COMPLETED", tick);
        _leasedSlots.Clear();
        _activeReservations.Clear();
        PortalOverride.ReleaseAllTokens();
        WeaponAuthority.ReleaseAll(tick);
        NativeSuppressionLease.ReleaseAll(tick, "V4_PLAN_COMPLETED");
        WeaponReadinessFsm.Reset();
        StuckController.Reset();
        if (Telemetry != null && !string.IsNullOrEmpty(planId))
        {
            Telemetry.PlansCompleted++;
            Telemetry.RecordEvent("V4_PLAN_COMPLETED", roundId, tick, new { plan_id = planId, cleanup_completed = true, suppression_leases_remaining = NativeSuppressionLease.ActiveLeaseCount });
            Telemetry.PersistSummary(_leasedSlots.Count, PortalOverride.ActiveTokenCount);
        }
        ActivePlan = null;
        BotA = null;
        BotB = null;
    }

    private V4BotTickCommand AbortAndReturn(int botSlot, string reason, int tick)
    {
        CancelAndRestoreUtilityAi(reason, tick);
        return Inactive(botSlot, reason);
    }

    private static PositioningV4PhaseRoute? GetRouteForPhase(PositioningV4BotRuntimeState st) => st.Phase switch
    {
        PositioningV4ExecutionPhase.OPENING_TRANSIT => st.Route.OpeningRoute,
        PositioningV4ExecutionPhase.STAGING_APPROACH or PositioningV4ExecutionPhase.STAGING_READY => st.Route.StagingRoute,
        _ => st.Route.FinalV3Route,
    };

    private static V4BotTickCommand Inactive(int slot, string reason) =>
        new(slot, false, PositioningV4ExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, false, reason);
}
