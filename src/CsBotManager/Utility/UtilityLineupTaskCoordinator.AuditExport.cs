using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public sealed partial class UtilityLineupTaskCoordinator
{
    public UtilityTaskAuditSnapshot ExportAuditSnapshot()
    {
        lock (_gate)
        {
            var reasonDict = Enum.GetValues<UtilityThrowRejectionReason>()
                .ToDictionary(r => r.ToString(), r => _rejectionsByReason.TryGetValue(r, out long c) ? c : 0L, StringComparer.Ordinal);
            var allTraces = _completedTraces.Concat(_activeBySlot.Values.Select(a => a.Trace)).ToList();
            return new UtilityTaskAuditSnapshot(
                TasksPlanned: Interlocked.Read(ref _tasksPlanned),
                TasksAccepted: Interlocked.Read(ref _tasksAccepted),
                StandSpotArrivals: Interlocked.Read(ref _standSpotArrivals),
                StabilizedReadyCount: Interlocked.Read(ref _stabilizedReadyCount),
                ThrowsStarted: Interlocked.Read(ref _throwsStarted),
                ThrowsConfirmed: Interlocked.Read(ref _throwsConfirmed),
                DetonationsConfirmed: Interlocked.Read(ref _detonationsConfirmed),
                TacticalEffectsVerified: Interlocked.Read(ref _tacticalEffectsVerified),
                LegitimateCancellations: Interlocked.Read(ref _legitimateCancellations),
                ContinuityResumedCount: Interlocked.Read(ref _continuityResumedCount),
                ControlResumedCount: Interlocked.Read(ref _controlResumedCount),
                PhysicalMovementObservedCount: Interlocked.Read(ref _physicalMovementObservedCount),
                AlliesBlindedInMatch: allTraces.Sum(t => t.AlliesBlindedCount),
                MaxAllyBlindDurationInMatch: allTraces.Select(t => t.MaxAllyBlindDuration).DefaultIfEmpty(0f).Max(),
                ActiveTaskCount: _activeBySlot.Count,
                RejectionsByReason: reasonDict,
                Tasks: allTraces);
        }
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"utility_task_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var snap = ExportAuditSnapshot();
        List<ContextualHeEvaluation> heCopy;
        List<FlashContextualTacticalRecord> flashCopy;
        lock (_gate)
        {
            heCopy = _heContextualEvaluations.ToList();
            flashCopy = _flashContextualRecords.ToList();
        }
        var roundIds = heCopy.Select(h => h.RoundId)
            .Concat(flashCopy.Select(f => f.RoundId))
            .Concat(snap.Tasks.Select(t => t.RoundId))
            .Where(r => r > 0)
            .Distinct()
            .OrderBy(r => r)
            .ToList();
        var roundSummaries = roundIds.Select(rid => new
        {
            round_id = rid,
            he_evals = heCopy.Count(h => h.RoundId == rid),
            he_approved = heCopy.Count(h => h.RoundId == rid && h.Approved),
            he_blocked = heCopy.Count(h => h.RoundId == rid && !h.Approved),
            flash_records = flashCopy.Count(f => f.RoundId == rid),
            flash_detonated = flashCopy.Count(f => f.RoundId == rid && f.DetonatedAt.HasValue),
            flash_allies_blinded = flashCopy.Where(f => f.RoundId == rid).Sum(f => f.AlliesBlindedCount),
            flash_enemies_blinded = flashCopy.Where(f => f.RoundId == rid).Sum(f => f.EnemiesBlindedCount)
        }).ToList();

        var payload = new
        {
            schema = "csbot.utility_task_audit.v3",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            build_dll_sha256 = BuildDllSha256,
            candidates_evaluated = Interlocked.Read(ref _candidatesEvaluated),
            filtered_inviable_before_plan = _filteredInviableByReason.ToDictionary(kv => kv.Key, kv => kv.Value),
            reassignments_triggered = Interlocked.Read(ref _reassignmentsTriggered),
            reassignments_succeeded = Interlocked.Read(ref _reassignmentsSucceeded),
            anti_flash_turn_away_count = Interlocked.Read(ref _antiFlashTurnAwayCount),
            tasks_planned = snap.TasksPlanned,
            tasks_accepted = snap.TasksAccepted,
            standspot_arrivals = snap.StandSpotArrivals,
            stabilized_ready = snap.StabilizedReadyCount,
            throws_started = snap.ThrowsStarted,
            throws_confirmed = snap.ThrowsConfirmed,
            detonations_confirmed = snap.DetonationsConfirmed,
            unattributed_detonations_count = Interlocked.Read(ref _unattributedDetonationsCount),
            unattributed_detonations = _unattributedDetonations,
            tactical_effects_verified = snap.TacticalEffectsVerified,
            legitimate_cancellations = snap.LegitimateCancellations,
            continuity_resumed = snap.ContinuityResumedCount,
            control_resumed_count = snap.ControlResumedCount,
            physical_movement_observed_count = snap.PhysicalMovementObservedCount,
            continuity_classifications = _continuityClassCounts.ToDictionary(kv => kv.Key, kv => kv.Value),
            utility_opportunity_counts = _opportunityCounts.ToDictionary(kv => kv.Key, kv => kv.Value),
            utility_opportunity_samples_count = _opportunitySamples.Count,
            utility_opportunity_samples = _opportunitySamples,
            reassignment_attempts_count = _reassignmentRecords.Count,
            reassignment_attempts = _reassignmentRecords,
            post_plant_molotov_decisions = GetPostPlantMolotovAuditRecords?.Invoke() ?? Array.Empty<object>(),
            allies_blinded_in_match = snap.AlliesBlindedInMatch,
            max_ally_blind_duration_in_match = MathF.Round(snap.MaxAllyBlindDurationInMatch, 2),
            active_task_count = snap.ActiveTaskCount,
            rejections_by_reason = snap.RejectionsByReason,
            flash_safety = FlashSafety.ExportTelemetrySnapshot(),
            he_contextual_audit = new
            {
                evaluations_total = Interlocked.Read(ref _heContextualEvaluationsTotal),
                approved_total = Interlocked.Read(ref _heContextualApprovedTotal),
                blocked_total = Interlocked.Read(ref _heContextualBlockedTotal),
                blocks_by_reason = _heContextualBlocksByReason.ToDictionary(kv => kv.Key, kv => kv.Value),
                buffer_cap = MaxHeContextualAuditEntries,
                recent_evaluations = heCopy
            },
            flash_contextual_evaluations_buffer_cap = MaxFlashContextualAuditEntries,
            flash_contextual_evaluations = flashCopy,
            ct_defensive_utility_categories = BuildCtDefensiveUtilityCategorySummary(snap.Tasks),
            round_summaries = roundSummaries,
            tasks = snap.Tasks
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        ExportFlashSafetyContextualAuditJson(outputDir);
        return path;
    }

    internal object GetCtDefensiveUtilityCategorySummarySnapshot()
    {
        return BuildCtDefensiveUtilityCategorySummary(ExportAuditSnapshot().Tasks);
    }

    private object BuildCtDefensiveUtilityCategorySummary(IReadOnlyList<UtilityTaskTraceRecord> tasks)
    {
        string[] kinds = { "smoke", "molotov", "hegrenade", "flashbang" };
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in kinds)
        {
            var kt = tasks.Where(t => t.Side == "CT" && string.Equals(t.UtilityKind, k, StringComparison.OrdinalIgnoreCase)).ToList();
            int thrown = kt.Count(t => t.GrenadeThrownConfirmed);
            int det = kt.Count(t => t.DetonationConfirmed);
            int eff = kt.Count(t => t.TacticalEffectVerified);
            long noInv = _opportunityCounts.Where(kv => kv.Key.StartsWith($"CT:{k}:NO_INVENTORY", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            long notJustified = _opportunityCounts.Where(kv => kv.Key.StartsWith($"CT:{k}:NO_TACTICAL_OPPORTUNITY", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:TIMING_EXPIRED", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:OBJECTIVE_PRIORITY", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            long blockedSafety = _opportunityCounts.Where(kv => kv.Key.StartsWith($"CT:{k}:FLASH_", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:HE_", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:WALL_OBSTRUCTION", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:COMBAT_PRIORITY", StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith($"CT:{k}:NO_RELIABLE_OCCLUSION", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            long otherOpp = _opportunityCounts.Where(kv => kv.Key.StartsWith($"CT:{k}:OTHER", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            string status = eff > 0 ? "TACTICAL_EFFECT_VERIFIED"
                : det > 0 ? "DETONATED"
                : thrown > 0 ? "THROWN"
                : kt.Count > 0 ? "SELECTED"
                : blockedSafety > 0 ? "BLOCKED_BY_SAFETY"
                : notJustified > 0 ? "NOT_TACTICALLY_JUSTIFIED"
                : noInv > 0 ? "NOT_AVAILABLE"
                : otherOpp > 0 ? "NOT_TACTICALLY_JUSTIFIED"
                : "NOT_AVAILABLE";
            result[k] = new
            {
                status,
                selected_count = kt.Count,
                thrown_count = thrown,
                detonated_count = det,
                tactical_effect_verified_count = eff,
                not_available_opp_count = noInv,
                not_tactically_justified_opp_count = notJustified,
                blocked_by_safety_opp_count = blockedSafety,
                other_opp_count = otherOpp
            };
        }
        return result;
    }

    public string ExportFlashSafetyContextualAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, "flash_safety_contextual_audit.json");
        List<FlashContextualTacticalRecord> flashCopy;
        lock (_gate)
        {
            flashCopy = _flashContextualRecords.ToList();
        }
        var payload = new
        {
            schema = "csbot.flash_safety_contextual_audit.v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            build_dll_sha256 = BuildDllSha256,
            records_count = flashCopy.Count,
            records = flashCopy,
            flash_safety_policy = FlashSafety.ExportTelemetrySnapshot()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        return path;
    }

}
