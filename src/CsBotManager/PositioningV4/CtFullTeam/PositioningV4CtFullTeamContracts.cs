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
using CsBotManager.Serialization;

namespace CsBotManager.PositioningV4.CtFullTeam;

public sealed record PositioningV4CtFeatureFlags
{
    // Feature flags CT obrigatoriamente default OFF (Stage 2)
    public bool PositioningV4CtFullTeamEnabled { get; init; } = false;
    public bool PositioningV4CtFiveBotEnabled { get; init; } = false;
    public bool PositioningV4CtRotationEnabled { get; init; } = false;
    public bool PositioningV4CtRetakeDefuseShadowEnabled { get; init; } = false;
    public bool PositioningV4CtShadowOnlyEnabled { get; init; } = false;

    public bool IsCtFullTeamActive =>
        PositioningV4CtFullTeamEnabled && PositioningV4CtFiveBotEnabled;

    public bool IsCtPhysicalControlActive =>
        IsCtFullTeamActive && !PositioningV4CtShadowOnlyEnabled;

    public static PositioningV4CtFeatureFlags DefaultOff() => new();

    public static PositioningV4CtFeatureFlags FromEnvironmentOrDefault() => new()
    {
        PositioningV4CtFullTeamEnabled = ReadFlag("CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"),
        PositioningV4CtFiveBotEnabled = ReadFlag("CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"),
        PositioningV4CtRotationEnabled = ReadFlag("CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED"),
        PositioningV4CtRetakeDefuseShadowEnabled = ReadFlag("CSBOT_POSITIONING_V4_CT_RETAKE_DEFUSE_SHADOW_ENABLED"),
        PositioningV4CtShadowOnlyEnabled = ReadFlag("CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED"),
    };

    private static bool ReadFlag(string key)
    {
        string? raw = Environment.GetEnvironmentVariable(key);
        return !string.IsNullOrWhiteSpace(raw) &&
               (raw.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("yes", StringComparison.OrdinalIgnoreCase));
    }
}

public enum CtRoleType
{
    A_ANCHOR,
    B_ANCHOR,
    MID_CONTROL,
    WINDOW_CONTROL,
    CONNECTOR_ROTATOR,
    FLEX_ROTATOR,
    SUPPORT,
    RETAKE_ENTRY,
    DEFUSER,
    SAVE,
}

public enum CtRoleReleaseStatus
{
    CONTRACT_ONLY,
    SHADOW_ONLY,
    EXECUTION_APPROVED,
    BLOCKED,
}

public enum CtTeamIntent
{
    STANDARD_2A_1MID_2B,
    A_HEAVY,
    B_HEAVY,
    MID_HEAVY,
    PASSIVE_DEFAULT,
    AGGRESSIVE_MID_CONTROL,
    A_ROTATION,
    B_ROTATION,
    A_RETAKE,
    B_RETAKE,
    SAVE_SETUP,
}

public enum CtSubgroupType
{
    A_DEFENSE,
    MID_CONTROL,
    B_DEFENSE,
    ROTATOR,
    RETAKE_GROUP,
}

public enum CtExecutionPhase
{
    FREEZE_PLAN_STABLE,
    PRE_ACTIVATION_VALIDATED,
    OPENING_DEPLOYMENT,
    DEFENSIVE_STAGING,
    DEFENSIVE_HOLD,
    ROTATION_TRANSIT,
    FINAL_APPROACH_V3,
    READY_ON_SPOT,
    PLAN_COMPLETED,
    PLAN_CANCELLED,
    UTILITY_RESTORED,
}

public sealed record CtFreezeBotInput(
    int Slot,
    bool IsAlive,
    bool HasDefuseKit,
    double X,
    double Y,
    double Z);

public sealed record CtSpotInput(
    string SpotId,
    string CanonicalSector, // "A", "Mid", "B"
    double X,
    double Y,
    double Z,
    double WatchYaw,
    double EstimatedTimeS = 10.0,
    bool RouteCertified = true);

public sealed record CtWatchIntent(
    string SpotId,
    string Sector,
    double ExpectedWatchYaw,
    double WatchArcDegrees,
    string ChokeCovered,
    bool CrossfireCandidate,
    bool FriendlyObstructionClear);

public sealed record CtInformationSnapshot(
    int Tick,
    double AgeMs,
    bool Confirmed,
    bool EnemyVisible,
    bool Contact,
    bool Damage,
    bool CriticalSound,
    bool C4Spotted,
    bool C4Dropped,
    bool PlantStarted,
    bool PlantConfirmed,
    string SuspectedSite, // "A", "B", "Mid", ""
    int AliveCtCount,
    bool SiteLost)
{
    public const double StaleThresholdMs = 6000.0;
    public bool IsStale => !Confirmed || AgeMs > StaleThresholdMs;
}

public enum CtMemberLossKind
{
    NONE,
    MEMBER_DEAD_CONFIRMED,
    MEMBER_DISCONNECTED_CONFIRMED,
    PAWN_HANDLE_STALE_CONFIRMED,
    MEMBER_INVALID_TRANSIENT,
    MEMBER_INVALID_PERSISTENT,
    COMBAT_PREEMPTION,
}

public enum CtRevalidationResult
{
    NONE,
    PENDING_MEMBER_REVALIDATION,
    MEMBER_REVALIDATED,
    MEMBER_DEAD_CONFIRMED,
    MEMBER_DISCONNECTED_CONFIRMED,
    MEMBER_INVALID_PERSISTENT,
}

public enum CtDegradedPolicyDecision
{
    CONTINUE_DEGRADED_DEFENSE,
    CANCEL_MEMBER_ONLY,
    CANCEL_SUBGROUP,
    CANCEL_FULL_TEAM,
    FALLBACK_SURVIVORS_TO_UTILITY,
}

public sealed class CtMemberRevalidationState
{
    public const int MaxConsecutiveInvalidTicks = 4; // 62.5ms @ 64Hz
    public int Slot { get; init; }
    public int InvalidFirstTick { get; init; }
    public int InvalidLastTick { get; set; }
    public int InvalidConsecutiveTicks { get; set; }
    public int RevalidationDeadlineTick { get; init; }
    public CtRevalidationResult Result { get; set; } = CtRevalidationResult.PENDING_MEMBER_REVALIDATION;
    public bool ControllerIdentityMatch { get; set; }
    public bool SlotIdentityMatch { get; set; }
    public bool PawnIdentityMatch { get; set; }
}

public sealed record CtDegradedExecutionIdentity(
    string Classification, // "INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS"
    int InitialTeamSize,
    int ActiveTeamSize,
    int LostMemberCount,
    string CtDegradedExecutionId,
    string ParentCtTeamPlanHash,
    string ActiveMemberSetHash,
    string LostMemberSetHash,
    string CoverageStateHash,
    string DegradationReason,
    int DegradationTick);

public sealed record PositioningV4CtMemberPlan(
    int Slot,
    CtRoleType Role,
    CtSubgroupType Subgroup,
    string TargetSpotId,
    string TargetSector,
    double TargetX,
    double TargetY,
    double TargetZ,
    string CorridorId,
    CtWatchIntent WatchIntent,
    double EstimatedArrivalS,
    string MemberPlanHash,
    CtCertifiedPhaseRoute? CertifiedRoute = null,
    CtCertifiedPhaseRoute? AlternativeRoute = null);

public sealed record PositioningV4CtSubgroupPlan(
    CtSubgroupType Subgroup,
    IReadOnlyList<int> MemberSlots,
    int LeaderSlot,
    string CorridorId,
    string SubgroupHash);

public sealed record PositioningV4CtFullTeamPlan(
    string CtTeamPlanId,
    int RoundId,
    string MapId,
    CtTeamIntent Intent,
    int CountA,
    int CountMid,
    int CountB,
    IReadOnlyList<PositioningV4CtMemberPlan> Members,
    IReadOnlyList<PositioningV4CtSubgroupPlan> Subgroups,
    string SnapshotHash,
    string CtTeamPlanHash,
    string CtDistributionHash,
    string CtRoleAssignmentHash,
    string WatchIntentHash,
    bool IsShadowOnly,
    IReadOnlyList<string>? ComplementaryPairLogs = null);

public sealed record CtRotationDecision(
    bool Allowed,
    CtTeamIntent TargetIntent,
    IReadOnlyList<int> RotatingSlots,
    string Reason,
    string HardBlockTriggered);

public sealed record CtRetakeDefuseShadowProposal(
    CtTeamIntent ProposalIntent,
    string Mode, // "SHADOW_ONLY" or "CONTRACT_ONLY"
    int QuorumCount,
    int? DefuserSlot,
    bool HasKit,
    string Reason);

public sealed record CtBotTickCommand(
    int BotSlot,
    bool V4Controlling,
    CtExecutionPhase Phase,
    bool HoldStop,
    float TargetX,
    float TargetY,
    float TargetZ,
    bool RequirePrimarySwitch,
    string Reason,
    bool UseInternalNavSteerFallback = true);

public static class CtHashUtil
{
    public static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
}

public sealed class PositioningV4CtTelemetryLogger : IDisposable
{
    public const int MaxTraceQueueCapacity = 4096;
    private readonly string _logDir;
    private readonly BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> _traceQueue = new(MaxTraceQueueCapacity);
    private readonly BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> _eventsQueue = new(1024);
    private readonly Task _traceWriterTask;
    private readonly Task _eventsWriterTask;
    private int _disposed;
    private int _traceOverflowCount;
    private int _traceWriteErrors;
    private int _traceRecordsWritten;
    private int _eventsWritten;

    public string SessionId { get; }
    public string TraceFilePath { get; }
    public string EventsFilePath { get; }
    public string RunId { get; set; } = $"ct_r1_{DateTime.UtcNow:yyyyMMddTHHmmssZ}";
    public int PlansCommitted { get; set; }
    public int ShadowPlansLogged { get; set; }
    public int PlansCompleted { get; set; }
    public int FullTeamCompletions { get; set; }
    public int DegradedCompletions { get; set; }
    public int PlansCancelled { get; set; }
    public int CollectiveCancellations { get; set; }
    public Dictionary<string, int> CancellationsByReason { get; } = new(StringComparer.Ordinal);
    public int ConcurrentAuthorityTicks { get; set; }
    public int HandoffsV4ToV3Approved { get; set; }
    public int Full5Of5Handoffs { get; set; }
    public int DegradedSurvivorHandoffs { get; set; }
    public int MemberLosses { get; set; }
    public int TransientInvalidRecoveries { get; set; }
    public int CleanupFailures { get; set; }
    public int SuppressedWeaponWritesCount { get; set; }
    public int TraceOverflowCount => Volatile.Read(ref _traceOverflowCount);
    public int TraceWriteErrors => Volatile.Read(ref _traceWriteErrors);
    public int TraceRecordsWritten => Volatile.Read(ref _traceRecordsWritten);
    public int EventsWritten => Volatile.Read(ref _eventsWritten);
    public int RotationShadowOrExecuted { get; set; }
    public int RetakeDefuseShadowEvents { get; set; }
    public int KnifeAtRiskViolations { get; set; }
    public int DuplicateDestinationViolations { get; set; }
    public int PartialCommitViolations { get; set; }
    public int SimultaneousFiveCtRotations { get; set; }
    public int SimultaneousSiteAbandonments { get; set; }
    public int OwnershipGapTicksTotal { get; set; }
    public int DualOwnerTicksTotal { get; set; }
    // Stage 2-R2 physical route fidelity metrics
    public int EdgeProfileActivations { get; set; }
    public int DirectEdgeActivations { get; set; }
    public int AlternativeRouteActivations { get; set; }
    public int ForbiddenEdgeRejections { get; set; }
    public int LocalRecoveryAttempts { get; set; }
    public int LocalRecoverySuccesses { get; set; }
    public int EdgeFailures { get; set; }
    public int ProfileMismatches { get; set; }
    public int EdgeStateResets { get; set; }
    public int DoubleAdvanceViolations { get; set; }
    public int RemainingDeadlineRejections { get; set; }
    // Stage 2-R2.1 single-step & spawn departure metrics
    public int ProfileReentryAfterConfirmCount { get; set; }
    public int ProfileDuplicateActivationCount { get; set; }
    public int StaleProfileInstanceCount { get; set; }
    public int SpawnDepartureWaveReleases { get; set; }
    public int SpawnDepartureHoldTicks { get; set; }
    public int SpawnDynamicCollisionsPrevented { get; set; }
    // Stage 2-R2.2 finalization metrics
    public int FalseTraversalConfirmations { get; set; }
    public int SameCorridorSimultaneousReleases { get; set; }
    public int ExitCorridorConfirmations { get; set; }
    public int BacktrackRejections { get; set; }
    public int MarketEntry1557Activations { get; set; }
    // Stage 2-SCOPE-R1 team-level egress & certified scope metrics
    public int EgressCapacityViolations { get; set; }
    public int SimultaneousFunnelOccupancyViolations { get; set; }
    public int EgressMembersDiverged { get; set; }
    public int EgressMembersCleared { get; set; }
    public int EgressHoldTicks { get; set; }
    public int EgressFailures { get; set; }
    public int ExcludedSpotSelectionViolations { get; set; }
    public int ShadowOnlyIntentExecutionViolations { get; set; }
    public int WindowControlTicksObserved { get; set; }
    public int WindowControlFacingTicks { get; set; }
    public int WindowControlHoldTicks { get; set; }
    public Dictionary<string, int> IntentsCommitted { get; } = new(StringComparer.OrdinalIgnoreCase);

    public PositioningV4CtTelemetryLogger(string logDir, string? sessionId = null)
    {
        _logDir = logDir;
        SessionId = PositioningV4TelemetryLogger.SanitizeOrCreateSessionId(sessionId);
        TraceFilePath = Path.Combine(_logDir, $"positioning_v4_ct_tick_trace_{SessionId}.jsonl");
        EventsFilePath = Path.Combine(_logDir, $"positioning_v4_ct_full_team_events_{SessionId}.jsonl");
        _traceWriterTask = Task.Run(() => DrainJsonlLoop(_traceQueue, TraceFilePath, isTrace: true));
        _eventsWriterTask = Task.Run(() => DrainJsonlLoop(_eventsQueue, EventsFilePath, isTrace: false));
    }

    private void DrainJsonlLoop(
        BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> queue,
        string path,
        bool isTrace)
    {
        StreamWriter? sw = null;
        try
        {
            Directory.CreateDirectory(_logDir);
            sw = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = false };
            int batch = 0;
            foreach (var item in queue.GetConsumingEnumerable())
            {
                if (item.Line != null)
                {
                    sw.WriteLine(item.Line);
                    if (isTrace) Interlocked.Increment(ref _traceRecordsWritten);
                    else Interlocked.Increment(ref _eventsWritten);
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
            try
            {
                while (queue.TryTake(out var rem))
                {
                    rem.Barrier?.TrySetResult(false);
                }
            }
            catch { }
        }
    }

    public bool TryEnqueueTickTrace(object traceRecord)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Increment(ref _traceOverflowCount);
            return false;
        }
        try
        {
            string line = JsonSerializer.Serialize(traceRecord);
            if (!_traceQueue.TryAdd((line, null)))
            {
                Interlocked.Increment(ref _traceOverflowCount);
                return false;
            }
            return true;
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
            return false;
        }
    }

    public void FlushTraceQueue(TimeSpan timeout)
    {
        FlushQueue(_traceQueue, _traceWriterTask, timeout);
        FlushQueue(_eventsQueue, _eventsWriterTask, timeout);
    }

    private void FlushQueue(
        BlockingCollection<(string? Line, TaskCompletionSource<bool>? Barrier)> queue,
        Task writerTask,
        TimeSpan timeout)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            try { writerTask.Wait(timeout); } catch { }
            return;
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            int addWaitMs = (int)Math.Clamp(timeout.TotalMilliseconds, 1.0, 500.0);
            if (queue.TryAdd((null, tcs), addWaitMs))
            {
                tcs.Task.Wait(timeout);
            }
            else if (Volatile.Read(ref _disposed) != 0)
            {
                writerTask.Wait(timeout);
            }
        }
        catch
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                try { writerTask.Wait(timeout); } catch { }
            }
        }
    }

    public void RecordEvent(string eventType, int roundId, int tick, object details)
    {
        var ev = new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            run_id = RunId,
            session_id = SessionId,
            side = "CT",
            event_type = eventType,
            round_id = roundId,
            tick,
            aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
            details,
        };
        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Increment(ref _traceOverflowCount);
            return;
        }
        try
        {
            string line = JsonSerializer.Serialize(ev);
            if (!_eventsQueue.TryAdd((line, null)))
            {
                Interlocked.Increment(ref _traceOverflowCount);
            }
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
    }

    public void PersistSummary(int activeLeasesRemaining, int activeReservationsRemaining, int activeWeaponOwnersRemaining, int activeSafeTimeOwnersRemaining)
    {
        FlushTraceQueue(TimeSpan.FromSeconds(2));
        try
        {
            Directory.CreateDirectory(_logDir);
            var summary = new
            {
                schema_version = "ct_full_team_summary_v2",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                run_id = RunId,
                session_id = SessionId,
                trace_file = Path.GetFileName(TraceFilePath),
                events_file = Path.GetFileName(EventsFilePath),
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                initial_5_of_5_commits = PlansCommitted,
                plans_committed = PlansCommitted,
                shadow_plans_logged = ShadowPlansLogged,
                plans_completed = PlansCompleted,
                full_team_completions = FullTeamCompletions,
                degraded_completions = DegradedCompletions,
                plans_cancelled = PlansCancelled,
                collective_cancellations = CollectiveCancellations,
                cancellations_by_reason = CancellationsByReason,
                concurrent_authority_ticks = ConcurrentAuthorityTicks,
                handoffs_v4_to_v3_approved = HandoffsV4ToV3Approved,
                full_5_of_5_handoffs = Full5Of5Handoffs,
                degraded_survivor_handoffs = DegradedSurvivorHandoffs,
                member_losses = MemberLosses,
                transient_invalid_recoveries = TransientInvalidRecoveries,
                cleanup_failures = CleanupFailures,
                trace_records_written = TraceRecordsWritten,
                trace_overflow_count = TraceOverflowCount,
                trace_write_errors = TraceWriteErrors,
                intents_committed = IntentsCommitted,
                rotation_events = RotationShadowOrExecuted,
                retake_defuse_shadow_events = RetakeDefuseShadowEvents,
                knife_at_risk_violations = KnifeAtRiskViolations,
                duplicate_destination_violations = DuplicateDestinationViolations,
                partial_commit_violations = PartialCommitViolations,
                simultaneous_five_ct_rotations = SimultaneousFiveCtRotations,
                simultaneous_site_abandonments = SimultaneousSiteAbandonments,
                ownership_gap_ticks_total = OwnershipGapTicksTotal,
                dual_owner_ticks_total = DualOwnerTicksTotal,
                edge_profile_activations = EdgeProfileActivations,
                direct_edge_activations = DirectEdgeActivations,
                alternative_route_activations = AlternativeRouteActivations,
                forbidden_edge_rejections = ForbiddenEdgeRejections,
                local_recovery_attempts = LocalRecoveryAttempts,
                local_recovery_successes = LocalRecoverySuccesses,
                edge_failures = EdgeFailures,
                profile_mismatches = ProfileMismatches,
                edge_state_resets = EdgeStateResets,
                double_advance_violations = DoubleAdvanceViolations,
                remaining_deadline_rejections = RemainingDeadlineRejections,
                profile_reentry_after_confirm = ProfileReentryAfterConfirmCount,
                profile_duplicate_activation = ProfileDuplicateActivationCount,
                stale_profile_instance = StaleProfileInstanceCount,
                spawn_departure_wave_releases = SpawnDepartureWaveReleases,
                spawn_departure_hold_ticks = SpawnDepartureHoldTicks,
                spawn_dynamic_collisions_prevented = SpawnDynamicCollisionsPrevented,
                false_traversal_confirmations = FalseTraversalConfirmations,
                same_corridor_simultaneous_releases = SameCorridorSimultaneousReleases,
                exit_corridor_confirmations = ExitCorridorConfirmations,
                backtrack_rejections = BacktrackRejections,
                market_entry_1557_1556_activations = MarketEntry1557Activations,
                egress_capacity_violations = EgressCapacityViolations,
                simultaneous_funnel_occupancy_violations = SimultaneousFunnelOccupancyViolations,
                egress_members_diverged = EgressMembersDiverged,
                egress_members_cleared = EgressMembersCleared,
                egress_hold_ticks = EgressHoldTicks,
                egress_failures = EgressFailures,
                excluded_spot_selection_violations = ExcludedSpotSelectionViolations,
                shadow_only_intent_execution_violations = ShadowOnlyIntentExecutionViolations,
                window_control_ticks_observed = WindowControlTicksObserved,
                window_control_facing_ticks = WindowControlFacingTicks,
                window_control_hold_ticks = WindowControlHoldTicks,
                active_leases_remaining = activeLeasesRemaining,
                active_reservations_remaining = activeReservationsRemaining,
                active_weapon_owners_remaining = activeWeaponOwnersRemaining,
                active_safetime_owners_remaining = activeSafeTimeOwnersRemaining,
                suppressed_weapon_writes_count = SuppressedWeaponWritesCount,
            };
            File.WriteAllText(
                Path.Combine(_logDir, "positioning_v4_ct_full_team_summary.json"),
                JsonSerializer.Serialize(summary, CsBotJsonOptions.Indented) + "\n");
        }
        catch
        {
            Interlocked.Increment(ref _traceWriteErrors);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _traceQueue.CompleteAdding(); } catch { }
        try { _eventsQueue.CompleteAdding(); } catch { }
        bool tDone = false;
        bool eDone = false;
        try { tDone = _traceWriterTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
        try { eDone = _eventsWriterTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
        if (tDone) { try { _traceQueue.Dispose(); } catch { } }
        if (eDone) { try { _eventsQueue.Dispose(); } catch { } }
    }
}
