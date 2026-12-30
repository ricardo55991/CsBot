using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
    public int ActiveRecoveryStartTick { get; set; } = -1;
    public float ActiveRecoveryOriginX { get; set; }
    public float ActiveRecoveryOriginY { get; set; }
    public float ActiveRecoveryX { get; set; }
    public float ActiveRecoveryY { get; set; }
    public float ActiveRecoveryZ { get; set; }
    public string ActiveRecoveryStrategy { get; set; } = "NONE";
    public int ActiveRecoveryStalledTicks { get; set; }
    public int ActiveRecoverySubProbe { get; set; }
    public double ActiveRecoveryOrigDirX { get; set; } = double.NaN;
    public double ActiveRecoveryOrigDirY { get; set; } = double.NaN;
    public double ActiveRecoveryBestDistToTarget { get; set; } = double.MaxValue;
    public double ActiveRecoveryPreFailedDirX { get; set; } = double.NaN;
    public double ActiveRecoveryPreFailedDirY { get; set; } = double.NaN;
    public string ActiveRecoveryPortalDigest { get; set; } = string.Empty;
    public int ActiveRecoverySrcAreaId { get; set; } = -1;
    public int ActiveRecoveryDstAreaId { get; set; } = -1;
    public PostRecoveryPortalMemory? PostRecoveryMemory { get; set; }
    public RecentObstacleMemory? RecentObstacle { get; set; }
    public int ConsecutivePhysicalWallContactTicks { get; set; }
    public float LastSteerDirX { get; set; }
    public float LastSteerDirY { get; set; }
    public bool LastTickWasHoldStop { get; set; }
    public int LastProactiveSteerTick { get; set; } = -999;
    public int LastProactiveSteerAreaIndex { get; set; } = -1;
    public float LastProactiveSteerBotX { get; set; }
    public float LastProactiveSteerBotY { get; set; }
    public float LastProactiveSteerTargetX { get; set; }
    public float LastProactiveSteerTargetY { get; set; }
    public float LastProactiveSteerTargetZ { get; set; }
    public bool HasCachedProactiveSteer { get; set; }
    public int LastStepUpJumpTick { get; set; } = -999;
    public NavProgressSample? LastNavProgressSample { get; set; }
    public bool IsLocallyPreempted { get; set; }
    public bool IsActivelyInThreatNow { get; set; }
    public int PreemptStartedTick { get; set; } = -1;
    public int LastThreatTick { get; set; } = -1;
    public int PreemptCount { get; set; }
    public int TeamHoldStartedTick { get; set; } = -1;
    public int CumulativeTeamHoldTicks { get; set; }
    public int LastTeamHoldTick { get; set; } = -1;
    public bool MadeProgressSinceLastPreempt { get; set; } = true;
    public int[] RecentPreemptStartTicks { get; } = new int[8];
    public int RecentPreemptStartCount { get; set; }
    public int LastPreemptedAtNavAreaIndex { get; set; } = -1;
    public float LastPreemptStartX { get; set; }
    public float LastPreemptStartY { get; set; }
    public double LastPreemptRemainingDistU { get; set; } = double.MaxValue;
    public bool ProtectC4CoverLatched { get; set; }
    public int LastProtectC4TraceTick { get; set; } = -999;
    public int LastProtectC4TraceAreaId { get; set; } = -1;
    public bool LastProtectC4TraceClear { get; set; }
    public V4TacticalContinuityDecisionKind LastContinuityDecisionKind { get; set; } = V4TacticalContinuityDecisionKind.CONTINUE_PLAN;
    public string LastContinuityReason { get; set; } = string.Empty;

    public void RecordPreemptStart(int tick, int navAreaIdx, float x, float y)
    {
        int idx = RecentPreemptStartCount % RecentPreemptStartTicks.Length;
        RecentPreemptStartTicks[idx] = tick;
        RecentPreemptStartCount++;
        LastPreemptedAtNavAreaIndex = navAreaIdx;
        LastPreemptStartX = x;
        LastPreemptStartY = y;
        MadeProgressSinceLastPreempt = false;
    }

    public int CountRapidPreemptions(int currentTick, int windowTicks, bool noProgressInArea)
    {
        int stored = Math.Min(RecentPreemptStartCount, RecentPreemptStartTicks.Length);
        int count = 0;
        for (int i = 0; i < stored; i++)
        {
            int age = currentTick - RecentPreemptStartTicks[i];
            if (age >= 0 && age <= windowTicks)
                count++;
        }
        // Se nao houve progresso desde a ultima preempcao e voltou muito rapido (< 96t), conta como flapping.
        if (noProgressInArea && stored > 0)
        {
            int lastIdx = (RecentPreemptStartCount - 1) % RecentPreemptStartTicks.Length;
            int lastAge = currentTick - RecentPreemptStartTicks[lastIdx];
            if (lastAge >= 0 && lastAge < 96 && count < PositioningV4TacticalContinuityEvaluator.MaxPreemptionsPerPlanSlot)
                count = Math.Max(count, 2);
        }
        return count;
    }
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
    bool DisableInternalNavSteerFallback = false,
    V4TacticalContinuityDecisionKind ContinuityDecision = V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
    bool SuspendedSelfOnly = false,
    bool ResumedFromPreemption = false,
    bool JustSuspendedThisTick = false,
    bool TriggerMacroReplan = false,
    V4PartnerTacticalAction PartnerAction = V4PartnerTacticalAction.None);

/// <summary>
/// Fase 2: Planejador tatico conjunto no freeze time para 2 bots TR (SUPPORT/LURK apenas;
/// ENTRY e BOMB_CARRIER estritamente bloqueados).
/// </summary>
public sealed class PositioningV4TeamPlanner
{
    private readonly PositioningV4GlobalRouteCertifier _certifier;
    private readonly PositioningV4SynchronizationController _sync;
    public PositioningV4GlobalRouteCertifier Certifier => _certifier;
    public PositioningV4SynchronizationController SyncCalculator => _sync;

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
public sealed class PositioningV4TelemetryLogger : IDisposable
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    private readonly string _logDir;
    private readonly List<object> _events = new();
    private readonly BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> _traceQueue = new(4096);
    private readonly Task _traceWriterTask;
    private volatile bool _dirCreated;
    private int _disposed;
    private int _traceRecordsWritten;
    private int _traceOverflowCount;
    private int _traceWriteErrors;
    public int PlansCommitted { get; set; }
    public int PlansCompleted { get; set; }
    public int PlansCancelled { get; set; }
    public Dictionary<string, int> CancellationsByReason { get; } = new(StringComparer.Ordinal);
    public int ConcurrentAuthorityTicks { get; set; }
    public int HandoffsV4ToV3Approved { get; set; }
    public int KnifeAtRiskViolations { get; set; }
    public int SimultaneousChokeViolations { get; set; }
    public int UnrecoveredStuckCount { get; set; }
    public int FallbackRestorations { get; set; }
    public int SuppressedWeaponWritesCount { get; set; }
    public int LocalCombatPreemptions { get; set; }
    public int PlansResumedAfterCombat { get; set; }
    public int PlansAdaptedOrReplanned { get; set; }
    public int MacroReplansDispatched { get; set; }
    public int TemporaryTeamHolds { get; set; }
    public Dictionary<string, int> ContinuityDecisionsByKind { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> SteeringRecoveryRejectReasons { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> FailClosedByReason { get; } = new(StringComparer.Ordinal);
    public int TickTraceRecordsWritten
    {
        get => Volatile.Read(ref _traceRecordsWritten);
        set => Volatile.Write(ref _traceRecordsWritten, value);
    }
    public int TraceOverflowCount => Volatile.Read(ref _traceOverflowCount);
    public int TraceWriteErrors => Volatile.Read(ref _traceWriteErrors);
    public Dictionary<string, int> IntentsCommitted { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string SessionId { get; }
    public string TraceFilePath { get; }
    public string EventsFilePath { get; }

    public static string SanitizeOrCreateSessionId(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        var sb = new StringBuilder(sessionId.Length);
        foreach (char c in sessionId.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
            else sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    public PositioningV4TelemetryLogger(string logDir, string? sessionId = null)
    {
        _logDir = logDir;
        SessionId = SanitizeOrCreateSessionId(sessionId);
        TraceFilePath = Path.Combine(_logDir, $"positioning_v4_tick_trace_{SessionId}.jsonl");
        EventsFilePath = Path.Combine(_logDir, $"positioning_v4_full_route_events_{SessionId}.jsonl");
        _traceWriterTask = Task.Run(DrainTraceLoop);
    }

    private SessionJsonlAsyncWriter? _eventsWriter;

    private void EnsureLogDir()
    {
        if (_dirCreated) return;
        Directory.CreateDirectory(_logDir);
        _dirCreated = true;
    }

    private void DrainTraceLoop()
    {
        StreamWriter? sw = null;
        try
        {
            Directory.CreateDirectory(_logDir);
            _dirCreated = true;
            sw = new StreamWriter(TraceFilePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = false };
            int batch = 0;
            foreach (var item in _traceQueue.GetConsumingEnumerable())
            {
                if (item.Line != null)
                {
                    sw.WriteLine(item.Line);
                    Interlocked.Increment(ref _traceRecordsWritten);
                    if (++batch >= 64)
                    {
                        sw.Flush();
                        batch = 0;
                    }
                }
                if (item.Barrier != null)
                {
                    sw.Flush();
                    batch = 0;
                    item.Barrier.TrySetResult(true);
                }
            }
            sw.Flush();
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
        finally
        {
            try { sw?.Flush(); } catch { }
            try { sw?.Dispose(); } catch { }
            // Libera qualquer barreira remanescente na fila para impedir hang até timeout
            try
            {
                while (_traceQueue.TryTake(out var rem))
                {
                    rem.Barrier?.TrySetResult(false);
                }
            }
            catch { }
        }
    }

    public void RecordTickTrace(object traceRecord)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Increment(ref _traceOverflowCount);
            return;
        }
        try
        {
            string line = JsonSerializer.Serialize(traceRecord);
            if (!_traceQueue.TryAdd((line, null)))
            {
                Interlocked.Increment(ref _traceOverflowCount);
            }
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
    }

    public void FlushTraceQueue(TimeSpan timeout)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            try { _traceWriterTask.Wait(timeout); } catch { }
            return;
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            int addWaitMs = (int)Math.Clamp(timeout.TotalMilliseconds, 1.0, 500.0);
            if (_traceQueue.TryAdd((null, tcs), addWaitMs))
            {
                tcs.Task.Wait(timeout);
            }
            else if (Volatile.Read(ref _disposed) != 0)
            {
                _traceWriterTask.Wait(timeout);
            }
        }
        catch
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                try { _traceWriterTask.Wait(timeout); } catch { }
            }
        }
    }

    public void RecordEvent(string eventType, int roundId, int tick, object details)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var ev = new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = SessionId,
            event_type = eventType,
            round_id = roundId,
            tick,
            aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
            details,
        };
        _events.Add(ev);
        try
        {
            if (_eventsWriter == null)
            {
                _eventsWriter = new SessionJsonlAsyncWriter(EventsFilePath, append: true);
            }
            _eventsWriter.EnqueueLine(JsonSerializer.Serialize(ev));
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
    }

    public void PersistSummary(int activeLeasesRemaining, int activeCorridorTokensRemaining)
    {
        FlushTraceQueue(TimeSpan.FromSeconds(2));
        try { _eventsWriter?.Flush(TimeSpan.FromSeconds(2)); } catch { }
        try
        {
            EnsureLogDir();
            var summary = new
            {
                schema_version = "2b12_r1_v4_runtime_telemetry_summary_v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                session_id = SessionId,
                trace_file = Path.GetFileName(TraceFilePath),
                events_file = Path.GetFileName(EventsFilePath),
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                plans_committed = PlansCommitted,
                plans_completed = PlansCompleted,
                plans_cancelled = PlansCancelled,
                cancellations_by_reason = CancellationsByReason,
                concurrent_authority_ticks = ConcurrentAuthorityTicks,
                handoffs_v4_to_v3_approved = HandoffsV4ToV3Approved,
                intents_committed = IntentsCommitted,
                knife_at_risk_violations = KnifeAtRiskViolations,
                simultaneous_choke_violations = SimultaneousChokeViolations,
                unrecovered_stuck_count = UnrecoveredStuckCount,
                fallback_restorations = FallbackRestorations,
                suppressed_weapon_writes_count = SuppressedWeaponWritesCount,
                local_combat_preemptions = LocalCombatPreemptions,
                plans_resumed_after_combat = PlansResumedAfterCombat,
                plans_adapted_or_replanned = PlansAdaptedOrReplanned,
                macro_replans_dispatched = MacroReplansDispatched,
                temporary_team_holds = TemporaryTeamHolds,
                continuity_decisions_by_kind = ContinuityDecisionsByKind,
                steering_recovery_reject_reasons = SteeringRecoveryRejectReasons,
                fail_closed_by_reason = FailClosedByReason,
                tick_trace_records_written = TickTraceRecordsWritten,
                trace_overflow_count = TraceOverflowCount,
                trace_write_errors = TraceWriteErrors,
                active_leases_remaining = activeLeasesRemaining,
                active_corridor_tokens_remaining = activeCorridorTokensRemaining,
                total_events = _events.Count,
            };
            File.WriteAllText(Path.Combine(_logDir, "positioning_v4_full_route_summary.json"),
                JsonSerializer.Serialize(summary, IndentedJsonOptions) + "\n");
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _eventsWriter?.Dispose(); } catch { }
        try { _traceQueue.CompleteAdding(); } catch { }
        bool finished = false;
        try { finished = _traceWriterTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        if (finished)
        {
            try { _traceQueue.Dispose(); } catch { }
        }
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
    public NavProgressTracker NavProgress { get; } = new();
    public PositioningV4SynchronizationController SyncController { get; }
    public PositioningV4ToV3Handoff HandoffGate { get; }
    public PositioningV4TeamPlanner Planner { get; }
    public PositioningV4TelemetryLogger? Telemetry { get; }
    public Func<float, float, float, float, float, float, bool?>? TryTraceSolidWall { get; set; }
    public Func<float, float, float, float, float, float, bool?>? TryTraceNavigationHull { get; set; }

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
        string? probeDigest = null,
        string? sessionId = null)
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
            Telemetry = new PositioningV4TelemetryLogger(logDir, sessionId);
    }

    public bool IsSlotControlledByV4(int botSlot) => IsActive && _leasedSlots.Contains(botSlot);

    public bool IsSlotInActiveV4Plan(int botSlot) =>
        IsActive && ActivePlan != null && (ActivePlan.SlotA == botSlot || ActivePlan.SlotB == botSlot);

    public bool IsSlotHoldingOrAnchored(int botSlot)
    {
        if (!IsSlotControlledByV4(botSlot)) return false;
        if (BotA != null && BotA.BotSlot == botSlot)
            return BotA.Phase >= PositioningV4ExecutionPhase.STAGING_READY && BotA.Phase != PositioningV4ExecutionPhase.FINAL_APPROACH_V3 && BotA.Phase != PositioningV4ExecutionPhase.PLAN_CANCELLED;
        if (BotB != null && BotB.BotSlot == botSlot)
            return BotB.Phase >= PositioningV4ExecutionPhase.STAGING_READY && BotB.Phase != PositioningV4ExecutionPhase.FINAL_APPROACH_V3 && BotB.Phase != PositioningV4ExecutionPhase.PLAN_CANCELLED;
        return false;
    }

    public bool IsNativeLocomotionSuppressionActiveForSlot(int botSlot) =>
        IsActive && _leasedSlots.Contains(botSlot) && NativeSuppressionLease.IsActiveForSlot(botSlot);

    public bool IsWeaponAuthorityActiveForSlot(int botSlot) => IsActive && WeaponAuthority.IsExclusiveOwner(botSlot);

    /// <summary>
    /// Consulta pura (AUTH-03): não incrementa SuppressedWeaponWritesCount.
    /// </summary>
    public bool CanExternalWriterModifyWeapon(int botSlot, bool isCombatEmergency) =>
        !IsActive || WeaponAuthority.CanExternalWriterModify(botSlot, isCombatEmergency);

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
    public bool TryCommitFreezePlan(PositioningV4TeamPlan plan, int tick, Func<int, bool>? externalOwnerCheck = null)
    {
        if (!Flags.IsFullRouteTrTwoBotActive || plan == null) return false;
        if (IsActive) return false; // zero overlap de planos no mesmo round
        if (plan.SlotA == plan.SlotB || plan.RouteA.SpotId == plan.RouteB.SpotId) return false;
        if (externalOwnerCheck != null && (!externalOwnerCheck(plan.SlotA) || !externalOwnerCheck(plan.SlotB)))
            return false;

        try
        {
            _leasedSlots.Clear();
            _activeReservations.Clear();
            PortalOverride.ReleaseAllTokens();
            WeaponAuthority.AcquireForPair(plan.SlotA, plan.SlotB, tick);
            NativeSuppressionLease.AcquireForPair(plan.SlotA, plan.SlotB, tick, plan.PlanHash);
            WeaponReadinessFsm.Reset();
            StuckController.Reset();
            NavProgress.Reset();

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

    public static double ComputeRemainingRouteDistanceUnits(
        PositioningV4Waypoint[] wps,
        int wpIdx,
        float x,
        float y,
        float z)
    {
        if (wps == null || wps.Length == 0) return 0.0;
        int start = Math.Clamp(wpIdx, 0, wps.Length - 1);
        double dx0 = wps[start].X - x;
        double dy0 = wps[start].Y - y;
        double total = Math.Sqrt(dx0 * dx0 + dy0 * dy0);
        for (int i = start; i < wps.Length - 1; i++)
        {
            double dx = wps[i + 1].X - wps[i].X;
            double dy = wps[i + 1].Y - wps[i].Y;
            total += Math.Sqrt(dx * dx + dy * dy);
        }
        return total;
    }

    public static double ComputeRemainingTopologicalDistanceUnits(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        float x,
        float y,
        float steerX,
        float steerY)
    {
        var areas = phaseRoute.NavAreas;
        if (areas == null || areas.Length == 0)
            return ComputeRemainingRouteDistanceUnits(phaseRoute.Waypoints, 0, x, y, 0f);
        int idx = Math.Clamp(currentAreaIndex, 0, areas.Length - 1);
        double total = Math.Sqrt((steerX - x) * (steerX - x) + (steerY - y) * (steerY - y));
        float px = steerX, py = steerY;
        for (int k = idx + 1; k < areas.Length - 1; k++)
        {
            if (nav.TryGetPortalMidpoint(areas[k], areas[k + 1], out float nx, out float ny, out _))
            {
                total += Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py));
                px = nx; py = ny;
            }
            else if (nav.TryGetAreaView(areas[k + 1], out var avNext))
            {
                total += Math.Sqrt((avNext.Cx - px) * (avNext.Cx - px) + (avNext.Cy - py) * (avNext.Cy - py));
                px = avNext.Cx; py = avNext.Cy;
            }
        }
        if (phaseRoute.Waypoints.Length > 0)
        {
            var endWp = phaseRoute.Waypoints[^1];
            total += Math.Sqrt((endWp.X - px) * (endWp.X - px) + (endWp.Y - py) * (endWp.Y - py));
        }
        return total;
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
        float currentSafeTime = 0f,
        double nearestTeammateX = double.NaN, double nearestTeammateY = double.NaN,
        V4TacticalContinuityContext? continuityContext = null)
    {
        if (!IsActive || Lifecycle == null || ActivePlan == null || BotA == null || BotB == null)
            return Inactive(botSlot, "V4_NOT_ACTIVE");

        var st = botSlot == BotA.BotSlot ? BotA : (botSlot == BotB.BotSlot ? BotB : null);
        if (st == null) return Inactive(botSlot, "SLOT_NOT_IN_V4_PLAN");

        bool resumedThisTick = false;
        V4PartnerTacticalAction partnerAction = V4PartnerTacticalAction.None;

        // 1. Avaliacao de interrupcao: contextual quando continuityContext fornecido; legado fail-closed caso contrario
        if (continuityContext.HasValue)
        {
            var rawCtx = continuityContext.Value;
            var partnerSt = botSlot == BotA.BotSlot ? BotB : BotA;
            bool partnerActiveCombat = rawCtx.PartnerInActiveCombat
                || rawCtx.PartnerEnemyVisible
                || (partnerSt.IsLocallyPreempted && partnerSt.IsActivelyInThreatNow);
            bool partnerHysteresisTail = partnerSt.IsLocallyPreempted && !partnerActiveCombat;
            int partnerPreemptElapsed = partnerSt.IsLocallyPreempted && partnerSt.PreemptStartedTick >= 0
                ? Math.Max(0, tick - partnerSt.PreemptStartedTick)
                : 0;
            bool partnerWithinBoundedDuel = partnerActiveCombat
                && partnerSt.IsLocallyPreempted
                && partnerPreemptElapsed < PositioningV4TacticalContinuityEvaluator.MaxLocalPreemptionTicks;

            bool noProgressSinceLastPreempt = !st.MadeProgressSinceLastPreempt && st.NavAreaIndex <= st.LastPreemptedAtNavAreaIndex;
            int rapidPreempts = st.CountRapidPreemptions(tick, PositioningV4TacticalContinuityEvaluator.OscillationWindowTicks, noProgressSinceLastPreempt);

            var effCtx = rawCtx with
            {
                PartnerInActiveCombat = partnerActiveCombat,
                PartnerInHysteresisTailOnly = partnerHysteresisTail,
                IsAlreadyLocallyPreempted = st.IsLocallyPreempted,
                RecentRapidPreemptionCount = rawCtx.RecentRapidPreemptionCount >= 0 ? rawCtx.RecentRapidPreemptionCount : rapidPreempts,
                SelfPhase = st.Phase,
                PartnerPhase = partnerSt.Phase,
            };

            bool selfThreatNow = PositioningV4TacticalContinuityEvaluator.HasImmediateSelfThreat(in effCtx);
            st.IsActivelyInThreatNow = selfThreatNow;
            if (selfThreatNow)
            {
                st.LastThreatTick = tick;
            }
            if ((st.IsLocallyPreempted && st.IsActivelyInThreatNow) || st.TeamHoldStartedTick >= 0)
            {
                Lifecycle.RecordContinuityPauseTick(tick);
            }

            int preemptElapsed = st.IsLocallyPreempted && st.PreemptStartedTick >= 0 ? Math.Max(0, tick - st.PreemptStartedTick) : 0;
            int holdElapsed = st.TeamHoldStartedTick >= 0 ? Math.Max(0, tick - st.TeamHoldStartedTick) : 0;

            // P3 #9: Se a histerese completou exatamente no tick limite (256t) sem nova ameaca, permite retomar em vez de disparar LOCAL_PREEMPTION_TIMEOUT
            int ticksSinceThreatPreCheck = st.LastThreatTick >= 0 ? Math.Max(0, tick - st.LastThreatTick) : PositioningV4TacticalContinuityEvaluator.ResumeHysteresisTicks;
            int evalPreemptElapsed = (st.IsLocallyPreempted && !selfThreatNow && ticksSinceThreatPreCheck >= PositioningV4TacticalContinuityEvaluator.ResumeHysteresisTicks && preemptElapsed == PositioningV4TacticalContinuityEvaluator.MaxLocalPreemptionTicks)
                ? preemptElapsed - 1
                : preemptElapsed;

            var cDec = PositioningV4TacticalContinuityEvaluator.Evaluate(
                in effCtx, isAlive, c4Valid, objectiveValid, plantIntent,
                st.PreemptCount, evalPreemptElapsed, holdElapsed,
                partnerWithinBoundedDuel: partnerWithinBoundedDuel,
                cumulativeTeamHoldTicks: st.CumulativeTeamHoldTicks);
            partnerAction = cDec.PartnerAction;

            bool decisionChanged = st.LastContinuityDecisionKind != cDec.Kind || !string.Equals(st.LastContinuityReason, cDec.Reason, StringComparison.Ordinal);
            st.LastContinuityDecisionKind = cDec.Kind;
            st.LastContinuityReason = cDec.Reason;

            if (decisionChanged && Telemetry != null)
            {
                string kindName = cDec.Kind.ToString();
                Telemetry.ContinuityDecisionsByKind[kindName] = Telemetry.ContinuityDecisionsByKind.GetValueOrDefault(kindName) + 1;
                if (cDec.Kind != V4TacticalContinuityDecisionKind.CONTINUE_PLAN)
                {
                    Telemetry.RecordEvent("V4_TACTICAL_CONTINUITY_DECISION", ActivePlan.RoundId, tick, new
                    {
                        plan_id = ActivePlan.PlanId,
                        bot_slot = botSlot,
                        decision = kindName,
                        reason = cDec.Reason,
                        partner_action = cDec.PartnerAction.ToString(),
                        phase = st.Phase.ToString(),
                        partner_phase = partnerSt.Phase.ToString(),
                        alive_tr = effCtx.AliveTrAllies,
                        confirmed_sector_enemies = effCtx.ConfirmedEnemiesInTargetSector,
                        confirmed_other_sector_enemies = effCtx.ConfirmedEnemiesInOtherSectors,
                        self_enemy_visible = effCtx.SelfEnemyVisible,
                        partner_enemy_visible = effCtx.PartnerEnemyVisible,
                        partner_within_bounded_duel = partnerWithinBoundedDuel,
                        rapid_preempts = effCtx.RecentRapidPreemptionCount,
                        preempt_count = st.PreemptCount,
                        hold_elapsed_ticks = holdElapsed,
                        cum_hold_ticks = st.CumulativeTeamHoldTicks,
                        self_damage_no_vision = effCtx.SelfDamageWithoutVision,
                        round_time_rem = Math.Round(effCtx.RoundTimeRemainingSeconds, 1),
                        c4_in_transit = effCtx.C4InTransit,
                        c4_near_site = effCtx.C4NearTargetSite,
                    });
                }
            }

            if (cDec.Kind == V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT)
            {
                st.TeamHoldStartedTick = -1;
                return AbortAndReturn(botSlot, cDec.Reason, tick) with { ContinuityDecision = cDec.Kind };
            }

            if (cDec.Kind == V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN)
            {
                st.TeamHoldStartedTick = -1;
                if (Telemetry != null) Telemetry.PlansAdaptedOrReplanned++;
                return AbortAndReturn(botSlot, cDec.Reason, tick) with
                {
                    ContinuityDecision = cDec.Kind,
                    TriggerMacroReplan = true,
                };
            }

            if (cDec.Kind == V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION)
            {
                st.TeamHoldStartedTick = -1;
                bool wasAlreadyPreempted = st.IsLocallyPreempted;
                if (!wasAlreadyPreempted)
                {
                    st.IsLocallyPreempted = true;
                    st.PreemptStartedTick = tick;
                    st.PreemptCount++;
                    st.RecordPreemptStart(tick, st.NavAreaIndex, x, y);
                    st.LastPreemptRemainingDistU = st.LastNavProgressSample?.RemainingNavDistanceUnits ?? double.MaxValue;
                    Lifecycle.RecordContinuityPauseTick(tick);
                    if (Telemetry != null) Telemetry.LocalCombatPreemptions++;
                }
                if (st.HoldingCorridorToken && !string.IsNullOrEmpty(st.ActiveChokeFrontierId))
                {
                    PortalOverride.ReleaseCorridorToken(st.ActiveChokeFrontierId, botSlot);
                    st.HoldingCorridorToken = false;
                    st.ActiveChokeFrontierId = string.Empty;
                }
                _leasedSlots.Remove(botSlot);
                WeaponAuthority.SuspendSlot(botSlot, tick);
                NativeSuppressionLease.SuspendSlot(botSlot, tick, cDec.Reason);
                ClearActiveRecovery(st);
                ClearPostRecoveryMemory(st);
                return new V4BotTickCommand(
                    botSlot, V4Controlling: false, st.Phase, HoldStop: false,
                    x, y, z, AllowKnife: false, RequirePrimarySwitch: false,
                    Reason: cDec.Reason,
                    ContinuityDecision: V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
                    SuspendedSelfOnly: true,
                    JustSuspendedThisTick: !wasAlreadyPreempted,
                    PartnerAction: cDec.PartnerAction);
            }

            if (st.IsLocallyPreempted)
            {
                int ticksSinceThreat = st.LastThreatTick >= 0 ? Math.Max(0, tick - st.LastThreatTick) : PositioningV4TacticalContinuityEvaluator.ResumeHysteresisTicks;
                if (ticksSinceThreat < PositioningV4TacticalContinuityEvaluator.ResumeHysteresisTicks)
                {
                    return new V4BotTickCommand(
                        botSlot, V4Controlling: false, st.Phase, HoldStop: false,
                        x, y, z, AllowKnife: false, RequirePrimarySwitch: false,
                        Reason: "LOCAL_PREEMPTION_HYSTERESIS_WAIT",
                        ContinuityDecision: V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
                        SuspendedSelfOnly: true,
                        JustSuspendedThisTick: false);
                }

                // Verificar viabilidade geometrica e de deadline para retomada segura
                var resumeRoute = GetRouteForPhase(st);
                bool canResume = resumeRoute != null && resumeRoute.NavAreas != null && resumeRoute.NavAreas.Length > 0;
                int reanchorIdx = st.NavAreaIndex;
                if (canResume && nav != null)
                {
                    var areas = resumeRoute!.NavAreas;
                    int matchIdx = currentNavAreaId > 0 ? Array.IndexOf(areas, currentNavAreaId) : -1;
                    if (matchIdx >= 0)
                    {
                        reanchorIdx = Math.Max(st.NavAreaIndex, matchIdx);
                    }
                    else
                    {
                        int probeIdx = Math.Clamp(st.NavAreaIndex, 0, areas.Length - 1);
                        if (nav.TryGetAreaView(areas[probeIdx], out var avP))
                        {
                            double dxR = x - avP.Cx, dyR = y - avP.Cy;
                            if (Math.Sqrt(dxR * dxR + dyR * dyR) > 220.0)
                                canResume = false;
                        }
                    }
                }

                if (!canResume)
                {
                    if (Telemetry != null) Telemetry.PlansAdaptedOrReplanned++;
                    return AbortAndReturn(botSlot, "RESUME_OFF_CORRIDOR_REPLAN", tick) with
                    {
                        ContinuityDecision = V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN,
                        TriggerMacroReplan = true,
                    };
                }

                st.IsLocallyPreempted = false;
                st.IsActivelyInThreatNow = false;
                st.PreemptStartedTick = -1;
                st.NavAreaIndex = reanchorIdx;
                st.WeaponBoundaryHoldStartTick = -1;
                st.LastX = x;
                st.LastY = y;
                st.LastZ = z;
                // P1 #4: Reseta estados transitorios por slot na retomada (preservando recovery budgets 1/2/38/64!)
                WeaponReadinessFsm.ReleaseSlot(botSlot);
                NavProgress.ResetSlot(botSlot);
                StuckController.ResetTransientCountersForSlot(botSlot);
                ClearPostRecoveryMemory(st);
                st.RecentObstacle = null;
                st.HasCachedProactiveSteer = false;
                st.ConsecutivePhysicalWallContactTicks = 0;
                st.LastSteerDirX = 0f;
                st.LastSteerDirY = 0f;
                st.LastTickWasHoldStop = false;

                _leasedSlots.Add(botSlot);
                WeaponAuthority.ResumeSlot(botSlot, tick);
                // P0 #2: Nunca ressuscita NativeSuppressionLease apos handoff atomico V4->V3 (>= FINAL_APPROACH_V3)
                if (st.Phase < PositioningV4ExecutionPhase.FINAL_APPROACH_V3)
                {
                    NativeSuppressionLease.ResumeSlot(botSlot, tick, ActivePlan.PlanHash);
                }
                resumedThisTick = true;
                if (Telemetry != null)
                {
                    Telemetry.PlansResumedAfterCombat++;
                    Telemetry.RecordEvent("V4_TACTICAL_CONTINUITY_RESUMED", ActivePlan.RoundId, tick, new
                    {
                        plan_id = ActivePlan.PlanId,
                        bot_slot = botSlot,
                        phase = st.Phase.ToString(),
                        nav_area_idx = reanchorIdx,
                        current_nav_area = currentNavAreaId,
                        preempt_count = st.PreemptCount,
                    });
                }
            }

            if (cDec.Kind == V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD)
            {
                Lifecycle.RecordContinuityPauseTick(tick);
                // P1 #6: Checar deadline e registrar trace durante hold para parceiro em combate
                if (Lifecycle.IsDeadlineExceededWithQuantization(tick, false, false, out string holdDlReason, out _))
                {
                    st.TeamHoldStartedTick = -1;
                    return AbortAndReturn(botSlot, holdDlReason, tick) with { ContinuityDecision = V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT };
                }
                if (st.TeamHoldStartedTick < 0)
                {
                    st.TeamHoldStartedTick = tick;
                    if (Telemetry != null) Telemetry.TemporaryTeamHolds++;
                }
                if (st.LastTeamHoldTick != tick)
                {
                    st.LastTeamHoldTick = tick;
                    st.CumulativeTeamHoldTicks++;
                }
                bool needPrimaryHold = !PositioningV4WeaponPolicyController.IsPrimaryOrSecondaryFirearmReady(activeWeapon, weaponDeployReady);
                var holdRoute = GetRouteForPhase(st);

                // T6 (P1 #2): Diferenciacao fisica fail-closed para ProtectC4Cover com validacao de aresta/DeltaZ, cache e histerese (28u/56u).
                bool holdStop = true;
                float coverX = x, coverY = y, coverZ = z;
                string coverMode = "HOLD_COVER";
                if (cDec.PartnerAction == V4PartnerTacticalAction.ProtectC4Cover
                    && effCtx.SelfCarryingC4
                    && nav != null
                    && holdRoute?.NavAreas != null
                    && st.NavAreaIndex > 0)
                {
                    int prevIdx = Math.Clamp(st.NavAreaIndex - 1, 0, holdRoute.NavAreas.Length - 1);
                    int prevAreaId = holdRoute.NavAreas[prevIdx];
                    int curAreaId = holdRoute.NavAreas[Math.Clamp(st.NavAreaIndex, 0, holdRoute.NavAreas.Length - 1)];
                    if (nav.TryGetAreaView(prevAreaId, out var prevAv))
                    {
                        double cdx = prevAv.Cx - x, cdy = prevAv.Cy - y;
                        double cDist = Math.Sqrt(cdx * cdx + cdy * cdy);
                        if (currentNavAreaId == prevAreaId || cDist <= 28.0)
                        {
                            st.ProtectC4CoverLatched = true;
                        }
                        else if (cDist >= 56.0 || (st.LastProtectC4TraceAreaId >= 0 && st.LastProtectC4TraceAreaId != prevAreaId))
                        {
                            st.ProtectC4CoverLatched = false;
                        }

                        if (!st.ProtectC4CoverLatched && currentNavAreaId != prevAreaId && cDist >= 36.0 && cDist <= 135.0)
                        {
                            double dzCover = prevAv.Cz - z;
                            bool edgeTraversable = dzCover <= 18.0 && dzCover >= -48.0;
                            if (edgeTraversable && curAreaId > 0 && prevAreaId > 0)
                            {
                                var revEdge = nav.EvaluateDirectedEdgeTraversability(curAreaId, prevAreaId, allowExplicitSpecialTransition: false);
                                edgeTraversable = revEdge.Traversable
                                    && revEdge.Status is DirectedEdgeTraversabilityStatus.ValidSharedPortal
                                        or DirectedEdgeTraversabilityStatus.ValidDescendingDrop
                                        or DirectedEdgeTraversabilityStatus.ValidSmallStepDisjoint;
                            }
                            if (edgeTraversable)
                            {
                                bool needTrace = st.LastProtectC4TraceAreaId != prevAreaId || (tick - st.LastProtectC4TraceTick) >= 8;
                                if (needTrace)
                                {
                                    // Fail-closed: exige confirmacao explicita (== false) de ausencia de parede!
                                    st.LastProtectC4TraceClear = TryTraceSolidWall?.Invoke(x, y, z + 32f, prevAv.Cx, prevAv.Cy, prevAv.Cz + 32f) == false;
                                    st.LastProtectC4TraceTick = tick;
                                    st.LastProtectC4TraceAreaId = prevAreaId;
                                }
                                if (st.LastProtectC4TraceClear)
                                {
                                    holdStop = false;
                                    coverX = prevAv.Cx;
                                    coverY = prevAv.Cy;
                                    coverZ = prevAv.Cz;
                                    coverMode = "FALLBACK_C4_COVER";
                                }
                            }
                        }
                    }
                }
                else
                {
                    st.ProtectC4CoverLatched = false;
                }

                RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
                    activeWeapon, activeWeaponHandle, nextPrimaryAttackTick, weaponDeployReady, 0,
                    needPrimaryHold ? "PRIMARY" : "KEEP", needPrimaryHold ? "PRIMARY_SWITCH" : coverMode,
                    "TEAM_HOLD", cDec.Reason, "NOT_STUCK", false, "NONE",
                    holdRoute?.DeadlineMs ?? PositioningV4TeamExecutionLifecycle.GlobalTacticalDeadlineMs,
                    forceWrite: resumedThisTick, currentSafeTime: currentSafeTime, tgtX: coverX, tgtY: coverY,
                    enemyVisible: enemyVisible, tookDamage: tookDamage);
                st.LastTickWasHoldStop = true;
                st.ConsecutivePhysicalWallContactTicks = 0;
                return new V4BotTickCommand(
                    botSlot, V4Controlling: true, st.Phase, HoldStop: holdStop,
                    coverX, coverY, coverZ, AllowKnife: false, RequirePrimarySwitch: needPrimaryHold,
                    Reason: cDec.Reason,
                    ContinuityDecision: V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD,
                    SuspendedSelfOnly: false,
                    ResumedFromPreemption: resumedThisTick,
                    PartnerAction: cDec.PartnerAction);
            }

            st.TeamHoldStartedTick = -1;
        }
        else
        {
            if (!isAlive) return AbortAndReturn(botSlot, "BOT_DEATH_INTERRUPTION", tick);
            if (!c4Valid) return AbortAndReturn(botSlot, "C4_REVISION_INCOMPATIBLE", tick);
            if (!objectiveValid) return AbortAndReturn(botSlot, "OBJECTIVE_REVISION_INCOMPATIBLE", tick);
            if (plantIntent) return AbortAndReturn(botSlot, "PLANT_INTENT_PREEMPT", tick);
            if (enemyVisible) return AbortAndReturn(botSlot, "ENEMY_VISIBLE_INTERRUPTION", tick);
            if (hasContact) return AbortAndReturn(botSlot, "CONTACT_INTERRUPTION", tick);
            if (tookDamage) return AbortAndReturn(botSlot, "DAMAGE_INTERRUPTION", tick);
            if (criticalSound) return AbortAndReturn(botSlot, "CRITICAL_SOUND_INTERRUPTION", tick);
        }

        // Deslocamento observado (computado antes do check de deadline para success-before-timeout ordering)
        double stepDisp = (st.LastX == 0 && st.LastY == 0 && st.LastZ == 0)
            ? 0.0
            : Math.Sqrt((x - st.LastX) * (x - st.LastX) + (y - st.LastY) * (y - st.LastY) + (z - st.LastZ) * (z - st.LastZ));
        bool positiveProgressPrev = stepDisp >= 1.2 || speed2D >= 35.0;
        st.TraveledDistanceU += stepDisp;
        st.LastX = x; st.LastY = y; st.LastZ = z;
        // Progresso real medido por reducao de distancia restante (ou topoProgressed), nunca deslocamento para tras!
        if (!st.MadeProgressSinceLastPreempt && st.RecentPreemptStartCount > 0 && st.LastNavProgressSample != null
            && st.LastPreemptRemainingDistU < double.MaxValue
            && st.LastNavProgressSample.RemainingNavDistanceUnits < st.LastPreemptRemainingDistU - 32.0)
        {
            st.MadeProgressSinceLastPreempt = true;
        }

        // Rota da fase ativa do bot
        var phaseRoute = GetRouteForPhase(st);
        var wps = phaseRoute?.Waypoints ?? Array.Empty<PositioningV4Waypoint>();
        if (phaseRoute == null || wps.Length == 0) return AbortAndReturn(botSlot, "EMPTY_PHASE_WAYPOINTS", tick);

        // M1: Expirar memoria pos-recovery e memoria espacial de obstaculo se ultrapassou TTL
        if (st.PostRecoveryMemory is { } preMem && tick > preMem.ExpiresAtTick)
        {
            ClearPostRecoveryMemory(st);
        }
        if (st.RecentObstacle is { } obsMem && !obsMem.IsActive(tick, x, y, maxActiveDistU: 96.0))
        {
            st.RecentObstacle = null;
            st.HasCachedProactiveSteer = false;
        }

        // Throttle de raytrace proativo (16 Hz em transito normal, 32 Hz se speed2D < 45 u/s ou deslize tangencial)
        bool inActiveRecoveryPre = st.ActiveRecoveryUntilTick >= tick;
        float lsdLenSq = st.LastSteerDirX * st.LastSteerDirX + st.LastSteerDirY * st.LastSteerDirY;
        double fwdSpeed = lsdLenSq > 0.25f ? (velX * st.LastSteerDirX + velY * st.LastSteerDirY) : speed2D;
        bool prevNoNavGain = st.LastNavProgressSample != null && st.LastNavProgressSample.NavProgressUnits <= 0.0;
        bool teammateAheadForWallCheck = lsdLenSq > 0.25f
            ? IsTeammateDirectlyAhead(x, y, x + st.LastSteerDirX * 32.0f, y + st.LastSteerDirY * 32.0f, nearestTeammateDistU, nearestTeammateX, nearestTeammateY)
            : nearestTeammateDistU < 38.0;
        if (inActiveRecoveryPre
            || st.HoldingCorridorToken
            || st.LastTickWasHoldStop
            || teammateAheadForWallCheck
            || (fwdSpeed > 18.0 && stepDisp >= 1.2))
        {
            st.ConsecutivePhysicalWallContactTicks = 0;
        }
        else if ((speed2D < 25.0 && stepDisp < 0.85)
                 || (lsdLenSq > 0.25f && fwdSpeed <= 12.0 && prevNoNavGain))
        {
            st.ConsecutivePhysicalWallContactTicks++;
            if (lsdLenSq > 0.25f && st.ConsecutivePhysicalWallContactTicks >= 12 && (st.ConsecutivePhysicalWallContactTicks % 12) == 0)
            {
                st.RecentObstacle = new RecentObstacleMemory(
                    x + st.LastSteerDirX * 14.0f,
                    y + st.LastSteerDirY * 14.0f,
                    tick + 64);
                st.HasCachedProactiveSteer = false;
            }
        }
        int minProactiveInterval = (speed2D < 45.0 || fwdSpeed <= 12.0) ? 2 : 4;
        double movedSinceSteer = st.HasCachedProactiveSteer
            ? Math.Sqrt((x - st.LastProactiveSteerBotX) * (x - st.LastProactiveSteerBotX) + (y - st.LastProactiveSteerBotY) * (y - st.LastProactiveSteerBotY))
            : double.MaxValue;
        bool needProactiveTrace = !inActiveRecoveryPre
            && (TryTraceSolidWall != null || st.RecentObstacle.HasValue)
            && (!st.HasCachedProactiveSteer
                || st.LastProactiveSteerAreaIndex != st.NavAreaIndex
                || (tick - st.LastProactiveSteerTick) >= minProactiveInterval
                || movedSinceSteer >= 12.0);
        // P1 #1: fora da rota certificada, sempre fornece raytrace real para fallback fail-closed de drop/rejoin.
        bool curAreaOnExpectedRoute = currentNavAreaId <= 0
            || phaseRoute.NavAreas == null
            || Array.IndexOf(phaseRoute.NavAreas, currentNavAreaId) >= Math.Max(0, st.NavAreaIndex - 2);
        bool passTraceForStep = needProactiveTrace || !curAreaOnExpectedRoute;

        // Avaliacao topologica portal-a-portal (2B.12-R3) antes do timeout (success-before-timeout ordering)
        CorridorSteeringStepResult? topo = nav != null
            ? CorridorSteering.EvaluateStep(
                nav, phaseRoute, st.NavAreaIndex, x, y, z, currentNavAreaId, st.PostRecoveryMemory, tick,
                tryTraceWall: passTraceForStep ? TryTraceSolidWall : null,
                tryTraceNavHull: passTraceForStep ? TryTraceNavigationHull : null,
                recentObstacleMemory: st.RecentObstacle,
                botVelZ: velZ)
            : null;
        if (topo != null && needProactiveTrace)
        {
            st.LastProactiveSteerTick = tick;
            st.LastProactiveSteerAreaIndex = st.NavAreaIndex;
            st.LastProactiveSteerBotX = x;
            st.LastProactiveSteerBotY = y;
            st.LastProactiveSteerTargetX = topo.SteerX;
            st.LastProactiveSteerTargetY = topo.SteerY;
            st.LastProactiveSteerTargetZ = topo.SteerZ;
            st.HasCachedProactiveSteer = true;
        }
        else if (topo != null && !inActiveRecoveryPre && st.HasCachedProactiveSteer
                 && st.LastProactiveSteerAreaIndex == st.NavAreaIndex
                 && !topo.TopologicalProgressMade
                 && !topo.OffRouteOvershootRejoin
                 && !string.Equals(topo.ProgressReason, "OFF_ROUTE_RETURN_TO_SRC", StringComparison.Ordinal)
                 && !string.Equals(topo.ProgressReason, "AIRBORNE_PORTAL_CROSSING", StringComparison.Ordinal)
                 && topo.TraversalState != PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED)
        {
            topo = topo with
            {
                SteerX = st.LastProactiveSteerTargetX,
                SteerY = st.LastProactiveSteerTargetY,
                SteerZ = st.LastProactiveSteerTargetZ,
            };
        }
        if (topo != null && st.PostRecoveryMemory is { } curMem && !curMem.IsActiveFor(topo.PortalDigest, tick))
        {
            ClearPostRecoveryMemory(st);
        }
        if (topo?.TraversalState == PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED)
        {
            RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
                activeWeapon, activeWeaponHandle, nextPrimaryAttackTick, weaponDeployReady, 0,
                "KEEP", "NONE", topo.CurrentPortalLabel, topo.ProgressReason,
                "OFF_ROUTE_UNRECOVERABLE", false, "CANCEL_FAIL_CLOSED", phaseRoute.DeadlineMs, forceWrite: true);
            return AbortAndReturn(botSlot, topo.ProgressReason, tick);
        }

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

        int curPortalSrc = (phaseRoute.NavAreas != null && st.NavAreaIndex >= 0 && st.NavAreaIndex < phaseRoute.NavAreas.Length) ? phaseRoute.NavAreas[st.NavAreaIndex] : -1;
        int curPortalDst = (phaseRoute.NavAreas != null && st.NavAreaIndex >= 0 && st.NavAreaIndex + 1 < phaseRoute.NavAreas.Length) ? phaseRoute.NavAreas[st.NavAreaIndex + 1] : -1;
        bool physicallyAtChoke = currentNavAreaId <= 0
            || currentNavAreaId == curPortalSrc
            || currentNavAreaId == curPortalDst
            || (topo != null && topo.PortalPlaneSignedDistU < PositioningV4CertifiedPortalTraversalController.PortalPlaneCrossingMinU);
        bool inNarrowChoke = topo != null
            ? (!string.IsNullOrEmpty(topo.ActiveChokeFrontierId) && !topo.OffRouteOvershootRejoin && physicallyAtChoke)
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
        int topoSteerAreaIdx = st.NavAreaIndex;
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
                    st.ActiveRecoveryStalledTicks = 0;
                    st.LastTickWasHoldStop = true;
                    st.ConsecutivePhysicalWallContactTicks = 0;
                    return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, topo.SteerX, topo.SteerY, topo.SteerZ,
                        AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "HOLD_BEFORE_CHOKE_FOR_PRIMARY_WEAPON");
                }
                st.WeaponBoundaryHoldStartTick = -1;
                st.NavAreaIndex = topo.NextAreaIndex;
                topoProgressed = topo.TopologicalProgressMade;
                if (topoProgressed && st.ActiveRecoveryUntilTick >= tick)
                {
                    // MOV-01 R12: Ao cruzar portal certificado / progredir topologicamente, limpa recovery imediatamente
                    // para jamais continuar empurrando ou saltando de volta para cima de mureta/borda.
                    ClearActiveRecovery(st);
                }
                if (topoProgressed)
                {
                    ClearPostRecoveryMemory(st);
                    st.ConsecutivePhysicalWallContactTicks = 0;
                    st.MadeProgressSinceLastPreempt = true;
                }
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
                st.LastTickWasHoldStop = true;
                st.ConsecutivePhysicalWallContactTicks = 0;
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
                st.LastTickWasHoldStop = true;
                st.ConsecutivePhysicalWallContactTicks = 0;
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
                    st.ActiveRecoveryStalledTicks = 0;
                    st.LastTickWasHoldStop = true;
                    st.ConsecutivePhysicalWallContactTicks = 0;
                    return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                        AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "HOLD_BEFORE_STAGING_FOR_PRIMARY_WEAPON",
                        ResumedFromPreemption: resumedThisTick);
                }
                st.WeaponBoundaryHoldStartTick = -1;
                st.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
                st.WaypointIndex = 0;
                st.NavAreaIndex = 0;
                st.LastPreemptedAtNavAreaIndex = -1;
                st.MadeProgressSinceLastPreempt = true;
                st.ProtectC4CoverLatched = false;
                st.RecentObstacle = null;
                st.HasCachedProactiveSteer = false;
                st.ConsecutivePhysicalWallContactTicks = 0;
                st.LastSteerDirX = 0f;
                st.LastSteerDirY = 0f;
                st.LastTickWasHoldStop = false;
                ClearActiveRecovery(st);
                ClearPostRecoveryMemory(st);
                StuckController.ResetTransientCountersForSlot(botSlot);
                if (Lifecycle.CurrentPhase == PositioningV4ExecutionPhase.OPENING_TRANSIT)
                    Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.STAGING_APPROACH, "OPENING_CHECKPOINT_REACHED", tick);
            }
            else if (st.Phase == PositioningV4ExecutionPhase.STAGING_APPROACH)
            {
                st.Phase = PositioningV4ExecutionPhase.STAGING_READY;
                st.StagingArrivedTick = tick;
                st.RecentObstacle = null;
                st.HasCachedProactiveSteer = false;
                st.ConsecutivePhysicalWallContactTicks = 0;
                st.LastSteerDirX = 0f;
                st.LastSteerDirY = 0f;
                st.LastTickWasHoldStop = false;
                ClearActiveRecovery(st);
                ClearPostRecoveryMemory(st);
                StuckController.ResetTransientCountersForSlot(botSlot);
                if (BotA.Phase == PositioningV4ExecutionPhase.STAGING_READY
                    && BotB.Phase == PositioningV4ExecutionPhase.STAGING_READY
                    && !BotA.IsLocallyPreempted
                    && !BotB.IsLocallyPreempted)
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
                    BotA.Phase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3; BotA.WaypointIndex = 0; BotA.NavAreaIndex = 0; BotA.LastPreemptedAtNavAreaIndex = -1; BotA.MadeProgressSinceLastPreempt = true; BotA.ProtectC4CoverLatched = false; BotA.RecentObstacle = null; BotA.HasCachedProactiveSteer = false; BotA.ConsecutivePhysicalWallContactTicks = 0; BotA.LastSteerDirX = 0f; BotA.LastSteerDirY = 0f; BotA.LastTickWasHoldStop = false; ClearActiveRecovery(BotA); ClearPostRecoveryMemory(BotA); StuckController.ResetTransientCountersForSlot(BotA.BotSlot);
                    BotB.Phase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3; BotB.WaypointIndex = 0; BotB.NavAreaIndex = 0; BotB.LastPreemptedAtNavAreaIndex = -1; BotB.MadeProgressSinceLastPreempt = true; BotB.ProtectC4CoverLatched = false; BotB.RecentObstacle = null; BotB.HasCachedProactiveSteer = false; BotB.ConsecutivePhysicalWallContactTicks = 0; BotB.LastSteerDirX = 0f; BotB.LastSteerDirY = 0f; BotB.LastTickWasHoldStop = false; ClearActiveRecovery(BotB); ClearPostRecoveryMemory(BotB); StuckController.ResetTransientCountersForSlot(BotB.BotSlot);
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
                    st.LastTickWasHoldStop = true;
                    st.ConsecutivePhysicalWallContactTicks = 0;
                    return new V4BotTickCommand(botSlot, true, PositioningV4ExecutionPhase.STAGING_READY, HoldStop: true,
                        tgtX, tgtY, tgtZ, AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "STAGING_SAFE_HOLD_FOR_PARTNER",
                        ResumedFromPreemption: resumedThisTick);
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
                st.LastTickWasHoldStop = true;
                st.ConsecutivePhysicalWallContactTicks = 0;
                return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                    AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: "V3_FINAL_DWELL",
                    ResumedFromPreemption: resumedThisTick);
            }
        }

        // 5. Stuck & Body-Block Detector (Fase 6 + 2B.12-R2 + P1A NavProgressUnits real + MOV-01 topo continuo)
        bool commandingMove = st.Phase != PositioningV4ExecutionPhase.STAGING_READY && st.Phase != PositioningV4ExecutionPhase.READY_ON_SPOT;
        float progressAnchorX = topo?.SteerX ?? 0f;
        float progressAnchorY = topo?.SteerY ?? 0f;
        if (nav != null && topo != null && phaseRoute.NavAreas != null
            && topoSteerAreaIdx >= 0 && topoSteerAreaIdx < phaseRoute.NavAreas.Length - 1
            && nav.TryGetPortalMidpoint(phaseRoute.NavAreas[topoSteerAreaIdx], phaseRoute.NavAreas[topoSteerAreaIdx + 1], out float pmx, out float pmy, out _))
        {
            progressAnchorX = pmx;
            progressAnchorY = pmy;
        }
        double remainingNavDistU = (nav != null && topo != null)
            ? ComputeRemainingTopologicalDistanceUnits(nav, phaseRoute, topoSteerAreaIdx, x, y, progressAnchorX, progressAnchorY)
            : ComputeRemainingRouteDistanceUnits(wps, wpIdx, x, y, z);
        string portalLabel = topo?.CurrentPortalLabel ?? $"WP_{wpIdx}";
        string routeKey = $"{st.Phase}:{phaseRoute.PhaseRouteHash ?? wps.Length.ToString()}";
        var navSample = NavProgress.EvaluateTick(new NavProgressTickInput(
            PlanId: ActivePlan.PlanId,
            AssignmentVersion: 1,
            Slot: botSlot,
            RouteKey: routeKey,
            CurrentPortal: portalLabel,
            IsAlive: isAlive,
            RemainingNavDistanceUnits: remainingNavDistU,
            PhysicalMovementObservedUnits: stepDisp,
            DeltaTimeSeconds: 1.0 / 64.0,
            HasWinningMoveIntent: commandingMove,
            WinningIntentApplied: commandingMove ? st.Phase.ToString() : "HOLD",
            IsLegitimateHold: !commandingMove,
            TopologicalProgressMade: topoProgressed,
            NearestTeammateDistanceUnits: nearestTeammateDistU,
            NearestTeammateSpeedUps: nearestTeammateSpeedUps));
        st.LastNavProgressSample = navSample;

        const double RecoveryProgressMinGainUnits = 0.75;
        bool wasInActiveRecovery = st.ActiveRecoveryUntilTick >= tick && !inNarrowChoke;
        bool recPhysProgress = false;
        if (wasInActiveRecovery)
        {
            double distToRecNow = Math.Sqrt((st.ActiveRecoveryX - x) * (st.ActiveRecoveryX - x) + (st.ActiveRecoveryY - y) * (st.ActiveRecoveryY - y));
            // M2: Progresso fisico real durante recovery exige reducao liquida da distancia ao alvo
            // usando exatamente o mesmo limiar (0.75u) que atualiza ActiveRecoveryBestDistToTarget:
            // elimina banda morta [0.5, 0.75) e impede micro-oscilacao lateral de mascarar travamento.
            recPhysProgress = distToRecNow < st.ActiveRecoveryBestDistToTarget - RecoveryProgressMinGainUnits;
        }

        var stDec = StuckController.Evaluate(new StuckEvaluationInput(
            botSlot, tick, st.Phase, stepDisp, navSample.NavProgressUnits, speed2D, commandingMove,
            nearestTeammateDistU, nearestTeammateSpeedUps, inNarrowChoke,
            TopologicalProgressMade: topoProgressed,
            PosX: x, PosY: y,
            InActiveRecovery: wasInActiveRecovery,
            RecoveryPhysicalProgressMade: recPhysProgress));
        if (stDec.MustCancelFailClosed)
        {
            if (Telemetry != null)
            {
                Telemetry.UnrecoveredStuckCount++;
                Telemetry.FailClosedByReason[stDec.Reason] = Telemetry.FailClosedByReason.GetValueOrDefault(stDec.Reason) + 1;
                Telemetry.RecordEvent("V4_RECOVERY_FAILCLOSED_DIAGNOSTIC", ActivePlan?.RoundId ?? 0, tick, new
                {
                    plan_id = ActivePlan?.PlanId ?? string.Empty,
                    bot_slot = botSlot,
                    phase = st.Phase.ToString(),
                    reason = stDec.Reason,
                    classification = stDec.Classification.ToString(),
                    topo_progressed = topoProgressed,
                    nav_progress_class = navSample.Classification.ToString(),
                    nav_progress_units = Math.Round(navSample.NavProgressUnits, 3),
                    cumulative_nav_progress_units = Math.Round(navSample.CumulativeNavProgressUnits, 3),
                    physical_step_units = Math.Round(stepDisp, 3),
                    speed2d = Math.Round(speed2D, 3),
                    nearest_teammate_dist_u = Math.Round(nearestTeammateDistU, 3),
                    nearest_teammate_speed_ups = Math.Round(nearestTeammateSpeedUps, 3),
                    inside_narrow_choke = inNarrowChoke,
                    in_active_recovery = wasInActiveRecovery,
                    active_recovery_stalled_ticks = st.ActiveRecoveryStalledTicks,
                    active_recovery_subprobe = st.ActiveRecoverySubProbe,
                    active_recovery_strategy = st.ActiveRecoveryStrategy,
                    active_recovery_portal_digest = st.ActiveRecoveryPortalDigest,
                    wall_contact_ticks = st.ConsecutivePhysicalWallContactTicks,
                    weapon_authority_owner = WeaponAuthority.IsExclusiveOwner(botSlot) ? "POSITIONING_V4_WEAPON_AUTHORITY_LEASE" : "NONE",
                    safetime_owner = NativeSuppressionLease.GetSafeTimeOwner(botSlot),
                    current_portal = topo?.CurrentPortalLabel ?? "WP",
                    topo_reason = topoReason,
                    reject_reason_count = Telemetry.SteeringRecoveryRejectReasons.Count
                });
            }
            RecordV4TickTraceIfNeeded(st, tick, x, y, z, velX, velY, velZ, currentNavAreaId,
                activeWeapon, effectiveHandle, effectiveNextAtk, primaryReadyNow, fsmDec.StabilityTicks,
                "KEEP", "NONE", topo?.CurrentPortalLabel ?? "WP", topoReason,
                stDec.Classification.ToString(), false, "CANCEL_FAIL_CLOSED", phaseRoute.DeadlineMs, forceWrite: true);
            return AbortAndReturn(botSlot, stDec.Reason, tick);
        }
        if (stDec.ShouldYieldForBodyBlock)
        {
            st.ActiveRecoveryStalledTicks = 0;
            st.LastTickWasHoldStop = true;
            st.ConsecutivePhysicalWallContactTicks = 0;
            return new V4BotTickCommand(botSlot, true, st.Phase, HoldStop: true, tgtX, tgtY, tgtZ,
                AllowKnife: false, RequirePrimarySwitch: requirePrimaryCmd, Reason: stDec.Reason);
        }

        // 6. Recovery Topologico Ordenado com persistencia bounded (40 ticks = 625ms) fora de choke
        // MOV-01 R12 + Onda 4.3: Exige bloqueio fisico real no degrau, cooldown de 48 ticks (750ms),
        // velZ quase zero (no chao) e teto livre (headClear) para eliminar loops de salto contra vergas/portas!
        bool canAttemptStepUp = (tick - st.LastStepUpJumpTick) >= 48 && MathF.Abs(velZ) < 15.0f;
        bool headClear = true;
        bool needHeadCheck = (topo?.PermissibleStepAhead ?? false) || stDec.ShouldAttemptBoundedRecovery || st.ActiveRecoveryUntilTick >= tick;
        if (canAttemptStepUp && needHeadCheck && TryTraceSolidWall != null)
        {
            // Fail-closed: exige confirmacao explicita (== false) de teto livre antes de autorizar salto.
            headClear = TryTraceSolidWall(x, y, z + 62.0f, x, y, z + 114.0f) == false;
        }
        bool teammateDirectlyAhead = IsTeammateDirectlyAhead(x, y, tgtX, tgtY, nearestTeammateDistU, nearestTeammateX, nearestTeammateY);
        bool blockedOnStep = IsForwardBlockedOnStep(x, y, tgtX, tgtY, velX, velY, stepDisp, speed2D);
        bool stepUpJump = (topo?.PermissibleStepAhead ?? false) && !inNarrowChoke && !teammateDirectlyAhead && canAttemptStepUp && headClear && blockedOnStep;
        float blkX = (nearestTeammateDistU < 64.0 && !double.IsNaN(nearestTeammateX)) ? (float)nearestTeammateX : float.NaN;
        float blkY = (nearestTeammateDistU < 64.0 && !double.IsNaN(nearestTeammateY)) ? (float)nearestTeammateY : float.NaN;
        string recNodeStr = "NONE";
        if (stDec.ShouldAttemptBoundedRecovery && !inNarrowChoke)
        {
            if (nav != null)
            {
                double rawPreDx = tgtX - x, rawPreDy = tgtY - y;
                double preLen = Math.Sqrt(rawPreDx * rawPreDx + rawPreDy * rawPreDy);
                double preFailDx = preLen > 1e-3 ? rawPreDx / preLen : double.NaN;
                double preFailDy = preLen > 1e-3 ? rawPreDy / preLen : double.NaN;
                var recNode = CorridorSteering.SelectTopologicalRecoveryNode(
                    nav, phaseRoute, st.NavAreaIndex, StuckController.GetPhaseRecoveries(botSlot, st.Phase),
                    x, y, z, TryTraceSolidWall, blkX, blkY,
                    failedDirX: preFailDx, failedDirY: preFailDy,
                    tryTraceNavHull: TryTraceNavigationHull);
                if (Telemetry != null && !string.IsNullOrEmpty(recNode.RejectionSummary))
                {
                    string key = $"{recNode.NodeStrategy}|{recNode.RejectionSummary}";
                    Telemetry.SteeringRecoveryRejectReasons[key] = Telemetry.SteeringRecoveryRejectReasons.GetValueOrDefault(key) + 1;
                }
                if (recNode.Valid && !recNode.BehindCompletedPortal)
                {
                    st.ActiveRecoveryStartTick = tick;
                    st.ActiveRecoveryOriginX = x;
                    st.ActiveRecoveryOriginY = y;
                    st.RecentObstacle = new RecentObstacleMemory(x, y, tick + 48);
                    st.HasCachedProactiveSteer = false;
                    st.ActiveRecoveryX = recNode.TargetX;
                    st.ActiveRecoveryY = recNode.TargetY;
                    st.ActiveRecoveryZ = recNode.TargetZ;
                    int recDurationTicks = string.Equals(recNode.NodeStrategy, "TANGENTIAL_OBSTACLE_BYPASS", StringComparison.Ordinal) ? 48 : 40;
                    st.ActiveRecoveryUntilTick = tick + recDurationTicks - 1;
                    st.ActiveRecoveryStrategy = $"{recNode.NodeStrategy}:area_{recNode.TargetAreaId}";
                    st.ActiveRecoveryStalledTicks = 0;
                    st.ActiveRecoverySubProbe = 0;
                    st.ActiveRecoveryBestDistToTarget = Math.Sqrt((recNode.TargetX - x) * (recNode.TargetX - x) + (recNode.TargetY - y) * (recNode.TargetY - y));
                    double odx = recNode.TargetX - x, ody = recNode.TargetY - y;
                    double olen = Math.Sqrt(odx * odx + ody * ody);
                    st.ActiveRecoveryOrigDirX = olen > 1e-3 ? odx / olen : double.NaN;
                    st.ActiveRecoveryOrigDirY = olen > 1e-3 ? ody / olen : double.NaN;
                    st.ActiveRecoveryPreFailedDirX = preFailDx;
                    st.ActiveRecoveryPreFailedDirY = preFailDy;
                    st.ActiveRecoveryPortalDigest = topo?.PortalDigest ?? string.Empty;
                    st.ActiveRecoverySrcAreaId = curPortalSrc;
                    st.ActiveRecoveryDstAreaId = curPortalDst;
                }
            }
            else if (wpIdx < wps.Length - 1 && dist2DWp < 145.0 && string.IsNullOrEmpty(wps[wpIdx + 1].ChokeFrontierId))
            {
                st.WaypointIndex = ++wpIdx;
                recNodeStr = $"LEGACY_WP_{wpIdx}";
            }
            float recTgtX = st.ActiveRecoveryUntilTick >= tick ? st.ActiveRecoveryX : tgtX;
            float recTgtY = st.ActiveRecoveryUntilTick >= tick ? st.ActiveRecoveryY : tgtY;
            float recTgtZ = st.ActiveRecoveryUntilTick >= tick ? st.ActiveRecoveryZ : tgtZ;
            float recStepRefZ = (topo?.PermissibleStepAhead == true) ? MathF.Max(recTgtZ, topo.SteerZ) : recTgtZ;
            bool recTeammateAhead = IsTeammateDirectlyAhead(x, y, recTgtX, recTgtY, nearestTeammateDistU, nearestTeammateX, nearestTeammateY);
            bool recBlockedOnStep = IsForwardBlockedOnStep(x, y, recTgtX, recTgtY, velX, velY, stepDisp, speed2D);
            stepUpJump = !recTeammateAhead && canAttemptStepUp && ShouldAuthorizeRecoveryStepUpJump(z, recStepRefZ, stepDisp, speed2D, velZ, headClear, blockedForwardOverride: recBlockedOnStep);
        }
        if (st.ActiveRecoveryUntilTick >= tick && !inNarrowChoke)
        {
            double distToRec = Math.Sqrt((st.ActiveRecoveryX - x) * (st.ActiveRecoveryX - x) + (st.ActiveRecoveryY - y) * (st.ActiveRecoveryY - y));
            double movedFromRecOrigin = Math.Sqrt((x - st.ActiveRecoveryOriginX) * (x - st.ActiveRecoveryOriginX) + (y - st.ActiveRecoveryOriginY) * (y - st.ActiveRecoveryOriginY));
            bool minDurationElapsed = st.ActiveRecoveryStartTick >= 0 && tick >= st.ActiveRecoveryStartTick + 8;
            bool isTangentialBypass = st.ActiveRecoveryStrategy.StartsWith("TANGENTIAL_OBSTACLE_BYPASS", StringComparison.Ordinal);
            bool closeSlowBlocker = nearestTeammateDistU < 52.0 && nearestTeammateSpeedUps < 80.0;
            bool canEarlyCancel = isTangentialBypass
                ? (!closeSlowBlocker && distToRec <= 12.0 && minDurationElapsed && movedFromRecOrigin >= 26.0)
                : (distToRec <= 18.0 && minDurationElapsed && movedFromRecOrigin >= 18.0);
            if (canEarlyCancel)
            {
                FinalizeCompletedRecovery(st, botSlot, x, y, tick);
            }
            else if (tick > st.ActiveRecoveryStartTick)
            {
                if (distToRec < st.ActiveRecoveryBestDistToTarget - RecoveryProgressMinGainUnits)
                {
                    st.ActiveRecoveryBestDistToTarget = distToRec;
                    st.ActiveRecoveryStalledTicks = 0;
                }
                else
                {
                    st.ActiveRecoveryStalledTicks = (stepDisp < 0.35 || distToRec >= st.ActiveRecoveryBestDistToTarget - 0.25)
                        ? st.ActiveRecoveryStalledTicks + 1
                        : 0;
                }
                if (nav != null && st.ActiveRecoveryStalledTicks >= 10 && st.ActiveRecoverySubProbe < 2 && (st.ActiveRecoveryUntilTick - tick) >= 10)
                {
                    double rawFdx = st.ActiveRecoveryX - x;
                    double rawFdy = st.ActiveRecoveryY - y;
                    double flen = Math.Sqrt(rawFdx * rawFdx + rawFdy * rawFdy);
                    double fdx = flen > 1e-3 ? rawFdx / flen : double.NaN;
                    double fdy = flen > 1e-3 ? rawFdy / flen : double.NaN;
                    double avoidX2 = !double.IsNaN(st.ActiveRecoveryOrigDirX) ? st.ActiveRecoveryOrigDirX : st.ActiveRecoveryPreFailedDirX;
                    double avoidY2 = !double.IsNaN(st.ActiveRecoveryOrigDirY) ? st.ActiveRecoveryOrigDirY : st.ActiveRecoveryPreFailedDirY;
                    int nextSubProbe = st.ActiveRecoverySubProbe + 1;
                    var reNode = CorridorSteering.SelectTopologicalRecoveryNode(
                        nav, phaseRoute, st.NavAreaIndex, StuckController.GetPhaseRecoveries(botSlot, st.Phase),
                        x, y, z, TryTraceSolidWall, blkX, blkY,
                        subProbe: nextSubProbe, failedDirX: fdx, failedDirY: fdy,
                        avoidDirX2: avoidX2, avoidDirY2: avoidY2,
                        tryTraceNavHull: TryTraceNavigationHull);
                    if (Telemetry != null && !string.IsNullOrEmpty(reNode.RejectionSummary))
                    {
                        string key = $"P{nextSubProbe}:{reNode.NodeStrategy}|{reNode.RejectionSummary}";
                        Telemetry.SteeringRecoveryRejectReasons[key] = Telemetry.SteeringRecoveryRejectReasons.GetValueOrDefault(key) + 1;
                    }
                    if (!reNode.Valid && nextSubProbe == 1)
                    {
                        nextSubProbe = 2;
                        reNode = CorridorSteering.SelectTopologicalRecoveryNode(
                            nav, phaseRoute, st.NavAreaIndex, StuckController.GetPhaseRecoveries(botSlot, st.Phase),
                            x, y, z, TryTraceSolidWall, blkX, blkY,
                            subProbe: nextSubProbe, failedDirX: fdx, failedDirY: fdy,
                            avoidDirX2: avoidX2, avoidDirY2: avoidY2,
                            tryTraceNavHull: TryTraceNavigationHull);
                    }
                    st.ActiveRecoverySubProbe = nextSubProbe;
                    st.ActiveRecoveryStalledTicks = 0;
                    if (reNode.Valid && !reNode.BehindCompletedPortal)
                    {
                        st.ActiveRecoveryX = reNode.TargetX;
                        st.ActiveRecoveryY = reNode.TargetY;
                        st.ActiveRecoveryZ = reNode.TargetZ;
                        st.ActiveRecoveryBestDistToTarget = Math.Sqrt(
                            (reNode.TargetX - x) * (reNode.TargetX - x)
                            + (reNode.TargetY - y) * (reNode.TargetY - y));
                        st.ActiveRecoveryStrategy = $"{reNode.NodeStrategy}_P{nextSubProbe}:area_{reNode.TargetAreaId}";
                    }
                }
            }
        }
        else if (st.ActiveRecoveryStartTick >= 0 || st.ActiveRecoveryUntilTick >= 0)
        {
            if (inNarrowChoke)
            {
                // M2/Choke invariant: ao entrar em narrow choke durante recovery, encerra recovery
                // sem resetar contadores transientes de stuck e sem gravar PostRecoveryMemory.
                ClearActiveRecovery(st);
            }
            else
            {
                FinalizeCompletedRecovery(st, botSlot, x, y, tick);
            }
        }
        bool inActiveRecovery = st.ActiveRecoveryUntilTick >= tick && !inNarrowChoke;
        if (inActiveRecovery)
        {
            tgtX = st.ActiveRecoveryX;
            tgtY = st.ActiveRecoveryY;
            tgtZ = st.ActiveRecoveryZ;
            recNodeStr = st.ActiveRecoveryStrategy;
            bool activeRecTeammateAhead = IsTeammateDirectlyAhead(x, y, tgtX, tgtY, nearestTeammateDistU, nearestTeammateX, nearestTeammateY);
            float activeStepRefZ = (topo?.PermissibleStepAhead == true) ? MathF.Max(tgtZ, topo.SteerZ) : tgtZ;
            bool activeRecBlockedOnStep = IsForwardBlockedOnStep(x, y, tgtX, tgtY, velX, velY, stepDisp, speed2D);
            stepUpJump = !activeRecTeammateAhead && canAttemptStepUp && ShouldAuthorizeRecoveryStepUpJump(z, activeStepRefZ, stepDisp, speed2D, velZ, headClear, blockedForwardOverride: activeRecBlockedOnStep);
        }
        if (stepUpJump)
        {
            st.LastStepUpJumpTick = tick;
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

        st.LastTickWasHoldStop = false;
        double outSteerDx = tgtX - x, outSteerDy = tgtY - y;
        double outSteerLen = Math.Sqrt(outSteerDx * outSteerDx + outSteerDy * outSteerDy);
        if (outSteerLen > 1e-3 && double.IsFinite(outSteerLen))
        {
            st.LastSteerDirX = (float)(outSteerDx / outSteerLen);
            st.LastSteerDirY = (float)(outSteerDy / outSteerLen);
        }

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
                && !inActiveRecovery && topo != null && topo.CertifiedPortalTraversalValid,
            ContinuityDecision: V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
            SuspendedSelfOnly: false,
            ResumedFromPreemption: resumedThisTick,
            PartnerAction: partnerAction);
    }

    private static bool IsForwardBlockedOnStep(
        float x, float y, float tgtX, float tgtY,
        float velX, float velY, double stepDisp, double speed2D)
    {
        if (stepDisp < 0.65 && speed2D < 45.0) return true;
        if (speed2D < 20.0) return false;
        double dx = tgtX - x, dy = tgtY - y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-3 || !double.IsFinite(len)) return false;
        double fwdSpeed = velX * (dx / len) + velY * (dy / len);
        return fwdSpeed <= 12.0;
    }

    private static bool IsTeammateDirectlyAhead(
        float x, float y, float tgtX, float tgtY,
        double nearestTeammateDistU, double nearestTeammateX, double nearestTeammateY)
    {
        if (!(nearestTeammateDistU < 38.0)) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y)
            || !double.IsFinite(tgtX) || !double.IsFinite(tgtY)
            || !double.IsFinite(nearestTeammateX) || !double.IsFinite(nearestTeammateY))
            return true;
        double mdx = tgtX - x, mdy = tgtY - y;
        double mlen = Math.Sqrt(mdx * mdx + mdy * mdy);
        double tdx = nearestTeammateX - x, tdy = nearestTeammateY - y;
        double tlen = Math.Sqrt(tdx * tdx + tdy * tdy);
        if (mlen <= 1e-3 || tlen <= 1e-3) return true;
        double dot = (mdx / mlen) * (tdx / tlen) + (mdy / mlen) * (tdy / tlen);
        return dot > 0.55;
    }

    private void FinalizeCompletedRecovery(PositioningV4BotRuntimeState st, int botSlot, float x, float y, int tick)
    {
        double movedFromRecOrigin = Math.Sqrt(
            (x - st.ActiveRecoveryOriginX) * (x - st.ActiveRecoveryOriginX)
            + (y - st.ActiveRecoveryOriginY) * (y - st.ActiveRecoveryOriginY));
        if (!string.IsNullOrEmpty(st.ActiveRecoveryPortalDigest) && movedFromRecOrigin >= 12.0)
        {
            st.PostRecoveryMemory = new PostRecoveryPortalMemory(
                st.ActiveRecoveryPortalDigest,
                st.ActiveRecoverySrcAreaId,
                st.ActiveRecoveryDstAreaId,
                st.ActiveRecoveryOriginX,
                st.ActiveRecoveryOriginY,
                st.ActiveRecoveryPreFailedDirX,
                st.ActiveRecoveryPreFailedDirY,
                x,
                y,
                tick + 96);
            // MOV-01 (P1): mantem memoria espacial adjacente por 48 ticks mesmo ao cruzar para o proximo portal.
            st.RecentObstacle = new RecentObstacleMemory(st.ActiveRecoveryOriginX, st.ActiveRecoveryOriginY, tick + 48);
            st.HasCachedProactiveSteer = false;
        }
        if (movedFromRecOrigin >= 18.0)
        {
            // M2: Recovery desengatou fisicamente -> concede janela limpa pos-recovery sem alterar budgets (1/2).
            StuckController.ResetTransientCountersForSlot(botSlot);
        }
        ClearActiveRecovery(st);
    }

    private static void ClearPostRecoveryMemory(PositioningV4BotRuntimeState st)
    {
        st.PostRecoveryMemory = null;
    }

    private static void ClearActiveRecovery(PositioningV4BotRuntimeState st)
    {
        st.ActiveRecoveryUntilTick = -1;
        st.ActiveRecoveryStartTick = -1;
        st.ActiveRecoveryStrategy = "NONE";
        st.ActiveRecoveryStalledTicks = 0;
        st.ActiveRecoverySubProbe = 0;
        st.ActiveRecoveryOrigDirX = double.NaN;
        st.ActiveRecoveryOrigDirY = double.NaN;
        st.ActiveRecoveryBestDistToTarget = double.MaxValue;
        st.ActiveRecoveryPreFailedDirX = double.NaN;
        st.ActiveRecoveryPreFailedDirY = double.NaN;
        st.ActiveRecoveryPortalDigest = string.Empty;
        st.ActiveRecoverySrcAreaId = -1;
        st.ActiveRecoveryDstAreaId = -1;
    }

    /// <summary>
    /// MOV-01 R12 + Onda 4.3: Autoriza impulso de step-up em recovery somente com teto livre, no chao (|velZ| < 15),
    /// bloqueio fisico real e degrau positivo real (5.5u..32u acima) — jamais em piso plano ou descida!
    /// </summary>
    public static bool ShouldAuthorizeRecoveryStepUpJump(
        float curZ, float targetZ, double stepDispUnits, double speed2D,
        float velZ = 0f, bool headClear = true, bool blockedForwardOverride = false)
    {
        if (!headClear || MathF.Abs(velZ) >= 15.0f) return false;
        float dz = targetZ - curZ;
        if (dz < 5.5f || dz > 32.0f) return false;
        return blockedForwardOverride || (stepDispUnits < 0.65 && speed2D < 45.0);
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
        else
        {
            Telemetry?.PersistSummary(_leasedSlots.Count, PortalOverride.ActiveTokenCount);
        }
        if (reason == "PLUGIN_UNLOAD")
        {
            Telemetry?.Dispose();
        }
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
            Telemetry.CancellationsByReason[reason] = Telemetry.CancellationsByReason.GetValueOrDefault(reason) + 1;
            Telemetry.FallbackRestorations++;
            Telemetry.RecordEvent("V4_PLAN_CANCELLED_UTILITY_RESTORED", roundId, tick, new { plan_id = planId, reason, cleanup_completed = true, suppression_leases_remaining = NativeSuppressionLease.ActiveLeaseCount });
            Telemetry.PersistSummary(_leasedSlots.Count, PortalOverride.ActiveTokenCount);
        }
        if (BotA != null) { ClearActiveRecovery(BotA); ClearPostRecoveryMemory(BotA); }
        if (BotB != null) { ClearActiveRecovery(BotB); ClearPostRecoveryMemory(BotB); }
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
        if (BotA != null) { ClearActiveRecovery(BotA); ClearPostRecoveryMemory(BotA); }
        if (BotB != null) { ClearActiveRecovery(BotB); ClearPostRecoveryMemory(BotB); }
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
