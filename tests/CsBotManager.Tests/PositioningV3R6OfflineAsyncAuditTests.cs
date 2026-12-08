using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.25-R6 — Fases B, C, D, E e F Offline (Somente em tests/, ZERO codigo em src/CsBotManager/).
/// Executa auditoria forense de sobreposicao assincrona real, comparacao prospectiva das 6 politicas de janela,
/// recertificacao integral C# de Bot A e Bot B no snapshot atual (sem cache stale), replay puro sincrono vs
/// assincrono sobre os 180 rounds / 19.344 snapshots causais e validacao operacional temporal (READY overlap >= 1000ms,
/// arrival skew <= 3000ms, starvation, separacao por estado de Bot A).
/// </summary>
public sealed class PositioningV3R6OfflineAsyncAuditTests
{
    private const double TickMs = 1000.0 / 64.0; // 15.625 ms
    private const double ContractDwellMs = 2500.0; // 2.5s real contract dwell (verified in R1/R2)
    private const double MinSimultaneousReadyMs = 1000.0; // Ajuste 5 pre-registered
    private const double MaxArrivalSkewMs = 3000.0; // Ajuste 5 pre-registered
    private const double RouteTimeoutMs = 18000.0; // Preserved RouteTimeoutSeconds = 18.0
    private const double RoundDurationMs = 115000.0; // Mirage round duration

    #region DTOs

    private sealed class RoundContextFileDto
    {
        [JsonPropertyName("grant_rounds")] public List<GrantRoundDto> GrantRounds { get; set; } = new();
    }

    private sealed class GrantRoundDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("runtime_round_instance_id")] public long RuntimeRoundInstanceId { get; set; }
        [JsonPropertyName("score_round_id")] public int ScoreRoundId { get; set; }
        [JsonPropertyName("first_tick")] public int FirstTick { get; set; }
        [JsonPropertyName("round_end_tick")] public int RoundEndTick { get; set; }
        [JsonPropertyName("grants")] public List<CommittedGrantDto> Grants { get; set; } = new();
        [JsonPropertyName("ticks")] public List<RoundTickDto> Ticks { get; set; } = new();
    }

    private sealed class CommittedGrantDto
    {
        [JsonPropertyName("bot_slot")] public int BotSlot { get; set; }
        [JsonPropertyName("projected_role")] public string ProjectedRole { get; set; } = string.Empty;
        [JsonPropertyName("neural_spot")] public string NeuralSpot { get; set; } = string.Empty;
        [JsonPropertyName("neural_sector")] public string NeuralSector { get; set; } = string.Empty;
        [JsonPropertyName("route_id")] public string RouteId { get; set; } = string.Empty;
        [JsonPropertyName("route_hash")] public string RouteHash { get; set; } = string.Empty;
        [JsonPropertyName("entry_certificate_hash")] public string EntryCertificateHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_revision")] public int? PlanRevision { get; set; }
        [JsonPropertyName("role_revision")] public int? RoleRevision { get; set; }
        [JsonPropertyName("target_bombsite")] public string TargetBombsite { get; set; } = string.Empty;
        [JsonPropertyName("lease_id")] public string LeaseId { get; set; } = string.Empty;
        [JsonPropertyName("reservation_id")] public string ReservationId { get; set; } = string.Empty;
        [JsonPropertyName("initial_nav_distance")] public double? InitialNavDistance { get; set; }
        [JsonPropertyName("budget_margin_ms")] public double? BudgetMarginMs { get; set; }
        [JsonPropertyName("grant_tick")] public int? GrantTick { get; set; }
        [JsonPropertyName("dwell_start_tick")] public int? DwellStartTick { get; set; }
        [JsonPropertyName("dwell_reset_ticks")] public List<int> DwellResetTicks { get; set; } = new();
        [JsonPropertyName("arrival_tick")] public int? ArrivalTick { get; set; }
        [JsonPropertyName("dwell_end_tick")] public int? DwellEndTick { get; set; }
        [JsonPropertyName("fallback_tick")] public int? FallbackTick { get; set; }
        [JsonPropertyName("release_tick")] public int? ReleaseTick { get; set; }
        [JsonPropertyName("fallback_reason")] public string FallbackReason { get; set; } = string.Empty;
        [JsonPropertyName("arrival_status")] public string ArrivalStatus { get; set; } = string.Empty;
    }

    private sealed class RoundTickDto
    {
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("bots")] public List<TickBotDto> Bots { get; set; } = new();
    }

    private sealed class TickBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("utility_spot")] public string UtilitySpot { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("stability_count")] public int StabilityCount { get; set; }
        [JsonPropertyName("role_ok")] public bool RoleOk { get; set; }
        [JsonPropertyName("conf_ok")] public bool ConfOk { get; set; }
        [JsonPropertyName("stab_ok")] public bool StabOk { get; set; }
        [JsonPropertyName("route_ok")] public bool RouteOk { get; set; }
        [JsonPropertyName("entry_ok")] public bool EntryOk { get; set; }
        [JsonPropertyName("budget_ok")] public bool BudgetOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("safe_ok")] public bool SafeOk { get; set; }
        [JsonPropertyName("dist_ok")] public bool DistOk { get; set; }
        [JsonPropertyName("res_ok")] public bool ResOk { get; set; }
        [JsonPropertyName("occ")] public bool Occ { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("canonical_eligible")] public bool CanonicalEligible { get; set; }
        [JsonPropertyName("primary_rej")] public string PrimaryRej { get; set; } = string.Empty;
        [JsonPropertyName("all_rejs")] public List<string> AllRejs { get; set; } = new();
        [JsonPropertyName("route_hash")] public string RouteHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("objective_tag")] public string ObjectiveTag { get; set; } = string.Empty;
        [JsonPropertyName("reserved_spot_ids")] public List<string> ReservedSpotIds { get; set; } = new();
        [JsonPropertyName("safe_redirect_blocks")] public List<string> SafeRedirectBlocks { get; set; } = new();
    }

    private sealed class SnapFileDto
    {
        [JsonPropertyName("snapshots")] public List<SnapDto> Snapshots { get; set; } = new();
    }

    private sealed class SnapDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("round")] public int Round { get; set; }
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("bots")] public List<SnapBotDto> Bots { get; set; } = new();
    }

    private sealed class SnapBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; } = true;
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("streaks_by_spot")] public Dictionary<string, int> StreaksBySpot { get; set; } = new();
        [JsonPropertyName("state_conf_ok")] public bool StateConfOk { get; set; }
        [JsonPropertyName("sector_conf_ok")] public bool SectorConfOk { get; set; }
        [JsonPropertyName("spot_conf_ok")] public bool SpotConfOk { get; set; }
        [JsonPropertyName("joint_margin_ok")] public bool JointMarginOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("safe_ok")] public bool SafeOk { get; set; }
        [JsonPropertyName("dist_ok")] public bool DistOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("reserved_spot_ids")] public List<string> ReservedSpotIds { get; set; } = new();
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
    }

    private sealed class RecertRouteResult
    {
        public bool Certified { get; init; }
        public string RejectReason { get; init; } = string.Empty;
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public string EntryCertHash { get; init; } = string.Empty;
        public double ExpectedDurationMs { get; init; }
        public double BudgetMarginMs { get; init; }
        public double NavDistance { get; init; }
        public PreparedNeuralRoute? Route { get; init; }
    }

    private sealed class AsyncOpportunityRecord
    {
        public string Source { get; init; } = string.Empty; // OBSERVED_GRANT_ROUND or REPLAY_180R
        public string Stage { get; init; } = string.Empty;
        public string RunId { get; init; } = string.Empty;
        public int Round { get; init; }
        public int GlobalRound { get; init; }
        public string DedupKey { get; init; } = string.Empty;
        public string OverlapClass { get; init; } = string.Empty;
        public string PrimaryState { get; init; } = string.Empty;
        public bool CountsTowardCoverage { get; init; }
        public int PrimarySlot { get; init; }
        public string PrimarySpot { get; init; } = string.Empty;
        public string PrimaryRole { get; init; } = string.Empty;
        public int PrimaryGrantTick { get; init; }
        public int SecondarySlot { get; init; }
        public string SecondarySpot { get; init; } = string.Empty;
        public string SecondaryRole { get; init; } = string.Empty;
        public int SecondaryRank { get; init; }
        public int SecondaryTick { get; init; }
        public int DeltaTicks { get; init; }
        public double DeltaMs { get; init; }
        public string SecondaryRouteId { get; init; } = string.Empty;
        public string SecondaryRouteHash { get; init; } = string.Empty;
        public string SecondaryEntryCertHash { get; init; } = string.Empty;
        public string SnapshotHash { get; init; } = string.Empty;
        public string PairLevel { get; init; } = string.Empty;
        public bool CrossRouteDeadlock { get; init; }
        public bool ReservationConflict { get; init; }
        public bool ObjectiveOrC4Changed { get; init; }
        public bool ExternalInterruption { get; init; }
        public double PrimaryRemainingToReadyMs { get; init; }
        public double SecondaryEstimatedToReadyMs { get; init; }
        public double ArrivalSkewMs { get; init; }
        public double PredictedReadyOverlapStartMs { get; init; }
        public double PredictedReadyOverlapMs { get; init; }
        public double PrimaryRemainingBudgetMs { get; init; }
        public double SecondaryRemainingBudgetMs { get; init; }
        public double RoundTimeRemainingMs { get; init; }
        public string RecertificationClass { get; init; } = string.Empty;
        public string OperationalValidityClass { get; init; } = string.Empty;
    }

    private sealed class ActiveReplayPrimary
    {
        public int Slot { get; init; }
        public string Role { get; init; } = string.Empty;
        public string SpotId { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float SpotX { get; init; }
        public float SpotY { get; init; }
        public float SpotZ { get; init; }
        public int GrantTick { get; init; }
        public int EstimatedReadyTick { get; init; }
        public int EstimatedDwellEndTick { get; init; }
        public string BombRevision { get; init; } = string.Empty;
        public string PlanSite { get; init; } = string.Empty;
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public PreparedNeuralRoute Route { get; init; } = null!;
        public bool Active { get; set; } = true;
        public string CloseReason { get; set; } = string.Empty;
    }

    #endregion

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static Dictionary<string, SpotMeta> LoadSpots(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            map[id] = new SpotMeta
            {
                Id = id,
                Sector = el.GetProperty("sector").GetString() ?? string.Empty,
                X = el.GetProperty("x").GetSingle(),
                Y = el.GetProperty("y").GetSingle(),
                Z = el.GetProperty("z").GetSingle(),
            };
        }
        return map;
    }

    private static double PercentileLinear(List<int> sortedVals, double p)
    {
        if (sortedVals.Count == 0) return 0.0;
        double k = (sortedVals.Count - 1) * p;
        int f = (int)Math.Floor(k), c = (int)Math.Ceiling(k);
        if (f == c) return Math.Round((double)sortedVals[f], 4);
        return Math.Round(sortedVals[f] * (c - k) + sortedVals[c] * (k - f), 4);
    }

    private static object ComputeWindowStats(HashSet<int> globalRounds1To180, int winSize)
    {
        var flags = Enumerable.Range(1, 180).Select(r => globalRounds1To180.Contains(r) ? 1 : 0).ToArray();
        int nFixed = 180 / winSize;
        var fixedCounts = new List<int>();
        for (int i = 0; i < nFixed; i++) fixedCounts.Add(flags.Skip(i * winSize).Take(winSize).Sum());
        var rollCounts = new List<int>();
        for (int i = 0; i <= 180 - winSize; i++) rollCounts.Add(flags.Skip(i).Take(winSize).Sum());
        var fS = fixedCounts.OrderBy(x => x).ToList();
        var rS = rollCounts.OrderBy(x => x).ToList();
        return new
        {
            window_size = winSize,
            fixed_windows = new
            {
                counts = fixedCounts,
                min = fS.First(),
                p10 = PercentileLinear(fS, 0.10),
                median = PercentileLinear(fS, 0.50),
                p90 = PercentileLinear(fS, 0.90),
                max = fS.Last(),
                windows_ge_5 = fixedCounts.Count(x => x >= 5),
                windows_ge_3 = fixedCounts.Count(x => x >= 3),
                windows_eq_0 = fixedCounts.Count(x => x == 0),
            },
            rolling_windows = new
            {
                count = rollCounts.Count,
                min = rS.First(),
                p10 = PercentileLinear(rS, 0.10),
                median = PercentileLinear(rS, 0.50),
                p90 = PercentileLinear(rS, 0.90),
                max = rS.Last(),
                windows_ge_5 = rollCounts.Count(x => x >= 5),
                pct_ge_5 = Math.Round(100.0 * rollCounts.Count(x => x >= 5) / rollCounts.Count, 2),
                windows_eq_0 = rollCounts.Count(x => x == 0),
            },
        };
    }

    /// <summary>
    /// Recertifica uma rota TR integralmente no snapshot atual (Ajuste 3: ZERO cache entre ticks).
    /// </summary>
    private static RecertRouteResult RecertifyRouteOnCurrentSnapshot(
        NavMeshGraph nav, float x, float y, float z, SpotMeta sp, double availableRouteTimeMs)
    {
        if (!PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                sp.Id, sp.Sector, x, y, z, sp.X, sp.Y, sp.Z, nav,
                out var built, out TrRouteBuildDiagnostics diag)
            || built is not { IsValidForBinding: true })
        {
            return new RecertRouteResult
            {
                Certified = false,
                RejectReason = string.IsNullOrWhiteSpace(diag.RouteBuildReason) ? "TR_ROUTE_BUILD_FAILED" : diag.RouteBuildReason,
            };
        }

        var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(
            built, nav, x, y, z, availableRouteTimeMs, out var rebindAudit);
        if (resolved == null)
        {
            return new RecertRouteResult
            {
                Certified = false,
                RejectReason = rebindAudit?.Decision ?? "TR_ROUTE_REBIND_FAILED",
            };
        }

        if (!PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out string scopeReason))
        {
            return new RecertRouteResult
            {
                Certified = false,
                RejectReason = string.IsNullOrWhiteSpace(scopeReason) ? "TR_ROUTE_SCOPE_REJECTED" : scopeReason,
            };
        }

        if (resolved.EntryCertification is not { Executable: true })
        {
            return new RecertRouteResult { Certified = false, RejectReason = "TR_ENTRY_NOT_CERTIFIED" };
        }

        double expMs = resolved.TotalExpectedRouteDurationMs > 0.0
            ? resolved.TotalExpectedRouteDurationMs
            : resolved.ExpectedDuration.TotalMilliseconds;
        double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, availableRouteTimeMs);
        if (!double.IsFinite(bm) || bm < 0.0)
        {
            return new RecertRouteResult { Certified = false, RejectReason = "TR_BUDGET_INSUFFICIENT", ExpectedDurationMs = expMs, BudgetMarginMs = bm };
        }

        double navDist = 0.0;
        if (resolved.Waypoints != null && resolved.Waypoints.Count >= 2)
        {
            for (int wi = 0; wi < resolved.Waypoints.Count - 1; wi++)
            {
                var p1 = resolved.Waypoints[wi];
                var p2 = resolved.Waypoints[wi + 1];
                navDist += Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y) + (p2.Z - p1.Z) * (p2.Z - p1.Z));
            }
        }
        if (navDist <= 0.0)
            navDist = Math.Sqrt((x - sp.X) * (x - sp.X) + (y - sp.Y) * (y - sp.Y) + (z - sp.Z) * (z - sp.Z));

        return new RecertRouteResult
        {
            Certified = true,
            RouteId = resolved.RouteId,
            RouteHash = resolved.WaypointSequenceSha256,
            EntryCertHash = PositioningV3SharedTeamCoordinator.ComputeEntryCertificateHash(resolved),
            ExpectedDurationMs = Math.Round(expMs, 2),
            BudgetMarginMs = Math.Round(bm, 2),
            NavDistance = Math.Round(navDist, 2),
            Route = resolved,
        };
    }

    [Fact]
    public void Run_R6_Offline_Phases_B_To_F_Audit_And_Replay()
    {
        string repo = RepoRoot();
        string baseDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1");
        string r3Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r3");
        string r5Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r5");
        string r6Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r6");

        string ctxPath = Path.Combine(r6Dir, "r6_async_round_context.json");
        string snapPath = Path.Combine(r3Dir, "selected_causal_snapshots_input.json");
        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        if (!File.Exists(ctxPath) || !File.Exists(snapPath) || !File.Exists(budgetPath))
            return;

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        double speedP50 = bDoc.RootElement.GetProperty("global_empirical_speed_ups").GetProperty("p50_median").GetDouble();
        double speedP05 = bDoc.RootElement.GetProperty("global_empirical_speed_ups").GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadSpots(repo);
        var roundCtx = JsonSerializer.Deserialize<RoundContextFileDto>(File.ReadAllText(ctxPath))!;
        var snapFile = JsonSerializer.Deserialize<SnapFileDto>(File.ReadAllText(snapPath))!;

        // Lookup exato de streaks_by_spot por (stage, round, tick, slot) para Rank-2..5 na Parte 1
        var streaksLookup = new Dictionary<(string stage, int round, int tick, int slot), Dictionary<string, int>>();
        foreach (var s in snapFile.Snapshots)
        {
            foreach (var b in s.Bots)
            {
                streaksLookup[(s.Stage, s.Round, s.Tick, b.Slot)] = b.StreaksBySpot;
            }
        }

        // =========================================================================
        // PARTE 1 (FASES B & D sobre os 29 Grants Reais Comprometidos em R1+R2)
        // =========================================================================
        var observedOpps = new List<AsyncOpportunityRecord>();
        var observedDedup = new HashSet<string>(StringComparer.Ordinal);
        var overlapWaterfall = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["SAME_TICK_COOCCURRENCE"] = 0,
            ["ASYNC_WHILE_A_IN_TRANSIT"] = 0,
            ["ASYNC_WHILE_A_READY"] = 0,
            ["ASYNC_WHILE_A_DWELL"] = 0,
            ["ASYNC_AFTER_A_RELEASE"] = 0,
            ["NO_TEMPORAL_COOCCURRENCE"] = 0,
        };
        var stateBreakdown = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["PRIMARY_IN_TRANSIT"] = 0,
            ["PRIMARY_IN_LOCAL_RECOVERY"] = 0,
            ["PRIMARY_READY_ON_SPOT"] = 0,
            ["PRIMARY_IN_DWELL"] = 0,
            ["EXCLUDED_AFTER_A_RELEASE"] = 0,
        };

        // Ajuste 9: Diagnostico fino durante janela ativa de Bot A (28 rounds com grant)
        var diagRoundsRoleCompat = new HashSet<string>();
        var diagRoundsConfPass = new HashSet<string>();
        var diagRoundsStab5 = new HashSet<string>();
        var diagRoundsRouteCert = new HashSet<string>();
        var diagRoundsAllExceptStab5 = new HashSet<string>();
        var diagRoundsAllExceptRoute = new HashSet<string>();
        var diagRoundsExactDuringA = new HashSet<string>();
        var diagRoundsExactAfterA = new HashSet<string>();

        // Ajuste 7: Starvation / Utility blocking durante reserva de Bot A
        int starvBlockedCount = 0;
        var starvBlockedSlots = new HashSet<int>();
        double starvBlockedDurationMs = 0.0;
        bool starvPrimaryProgress = true;
        int starvStalledBlocks = 0;

        foreach (var gr in roundCtx.GrantRounds)
        {
            string rKey = $"{gr.Stage}|R{gr.ScoreRoundId}";
            int globalRound = gr.Stage == "R1" ? gr.ScoreRoundId : (120 + gr.ScoreRoundId);
            if (gr.Grants.Count == 0) continue;

            // Bot A = primeiro grant comprometido do round
            var gA = gr.Grants[0];
            if (!gA.GrantTick.HasValue || !spots.TryGetValue(gA.NeuralSpot, out var spA)) continue;

            int tGrantA = gA.GrantTick.Value;
            // Ajuste 1: fim estrito de grant ativo de A = primeiro evento entre fallback, arrival/dwell_end ou release
            int tEndA = new[] { gA.FallbackTick, gA.ArrivalTick, gA.DwellEndTick, gA.ReleaseTick }
                .Where(x => x.HasValue && x.Value >= tGrantA)
                .Select(x => x!.Value)
                .DefaultIfEmpty(tGrantA)
                .Min();

            bool roundHadAnyAsyncOpp = false;
            double? prevDistAToSpot = null;

            foreach (var tk in gr.Ticks)
            {
                if (tk.Tick < tGrantA) continue;

                var botA = tk.Bots.FirstOrDefault(b => b.Slot == gA.BotSlot);
                double roundElapsedMs = Math.Max(0.0, (tk.Tick - gr.FirstTick) * TickMs);
                double roundRemMs = Math.Max(0.0, RoundDurationMs - roundElapsedMs);
                double authElapsedMs = Math.Max(0.0, (tk.Tick - tGrantA) * TickMs);
                double authRemBudgetMs = Math.Max(0.0, RouteTimeoutMs - authElapsedMs);

                // Determinar estado exato de Bot A (Ajustes 1 e 4)
                bool isAfterRelease = tk.Tick >= tEndA;
                string primaryState;
                string overlapClass;
                bool aHasActiveOwnership = !isAfterRelease
                    && !string.IsNullOrWhiteSpace(gA.LeaseId)
                    && !string.IsNullOrWhiteSpace(gA.ReservationId)
                    && authRemBudgetMs > 0.0
                    && botA != null
                    && botA.PosKnown
                    && !botA.PlantIntent
                    && string.Equals(botA.BombRevision, gA.BombRevision, StringComparison.Ordinal)
                    && (string.IsNullOrWhiteSpace(gA.TargetBombsite) || string.Equals(botA.PlanSite, gA.TargetBombsite, StringComparison.OrdinalIgnoreCase));

                if (isAfterRelease)
                {
                    primaryState = "EXCLUDED_AFTER_A_RELEASE";
                    overlapClass = "ASYNC_AFTER_A_RELEASE";
                }
                else if (tk.Tick == tGrantA)
                {
                    primaryState = "PRIMARY_IN_TRANSIT";
                    overlapClass = "SAME_TICK_COOCCURRENCE";
                }
                else if (gA.DwellStartTick.HasValue && tk.Tick >= gA.DwellStartTick.Value)
                {
                    bool isReadyBoundary = tk.Tick <= gA.DwellStartTick.Value + 16;
                    primaryState = isReadyBoundary ? "PRIMARY_READY_ON_SPOT" : "PRIMARY_IN_DWELL";
                    overlapClass = isReadyBoundary ? "ASYNC_WHILE_A_READY" : "ASYNC_WHILE_A_DWELL";
                }
                else if (gA.DwellResetTicks.Any(rt => Math.Abs(rt - tk.Tick) <= 32))
                {
                    primaryState = "PRIMARY_IN_LOCAL_RECOVERY";
                    overlapClass = "ASYNC_WHILE_A_IN_TRANSIT";
                }
                else
                {
                    primaryState = "PRIMARY_IN_TRANSIT";
                    overlapClass = "ASYNC_WHILE_A_IN_TRANSIT";
                }

                // Progresso de Bot A para auditoria de starvation (Ajuste 7)
                double curDistA = botA != null && botA.PosKnown
                    ? Math.Sqrt((botA.X - spA.X) * (botA.X - spA.X) + (botA.Y - spA.Y) * (botA.Y - spA.Y))
                    : 0.0;
                bool aMadeProgress = !prevDistAToSpot.HasValue || curDistA < prevDistAToSpot.Value - 4.0 || primaryState is "PRIMARY_READY_ON_SPOT" or "PRIMARY_IN_DWELL";
                if (!isAfterRelease && botA != null && botA.PosKnown) prevDistAToSpot = curDistA;

                // Verificar starvation sobre outros bots enquanto A mantem reserva ativa
                if (aHasActiveOwnership)
                {
                    foreach (var other in tk.Bots)
                    {
                        if (other.Slot == gA.BotSlot || other.IsCarrier) continue;
                        bool blockedByARes = (!other.ResOk && string.Equals(other.SelectedSpotId, gA.NeuralSpot, StringComparison.OrdinalIgnoreCase))
                            || string.Equals(other.UtilitySpot, gA.NeuralSpot, StringComparison.OrdinalIgnoreCase);
                        if (blockedByARes)
                        {
                            starvBlockedCount++;
                            starvBlockedSlots.Add(other.Slot);
                            starvBlockedDurationMs += 16.0 * TickMs;
                            if (!aMadeProgress)
                            {
                                starvStalledBlocks++;
                                starvPrimaryProgress = false;
                            }
                        }
                    }
                }

                // Avaliar cada outro bot TR nao-portador (Bot B) com codigo C# real (Rank-1 + Top-5)
                foreach (var b in tk.Bots)
                {
                    if (b.Slot == gA.BotSlot || b.IsCarrier || !b.PosKnown) continue;

                    var roleB = string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase)
                        ? TrOffensiveRole.LURK
                        : (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
                    var allowedSecB = CanonicalSectorNormalizer.Normalize(b.AllowedSector);

                    if (aHasActiveOwnership)
                    {
                        if (b.RoleOk || roleB is TrOffensiveRole.SUPPORT or TrOffensiveRole.LURK) diagRoundsRoleCompat.Add(rKey);
                        if (b.ConfOk) diagRoundsConfPass.Add(rKey);
                        if (b.StabOk) diagRoundsStab5.Add(rKey);
                    }

                    // Testar Rank-1 e Top-5 com recertificacao real C# (sem cache!)
                    var candidateSpots = new List<(int rank, string spotId)>();
                    if (!string.IsNullOrWhiteSpace(b.SelectedSpotId))
                        candidateSpots.Add((1, b.SelectedSpotId));
                    for (int ri = 0; ri < b.Top5Spots.Count; ri++)
                    {
                        string sid = b.Top5Spots[ri];
                        if (!string.IsNullOrWhiteSpace(sid) && !candidateSpots.Any(x => string.Equals(x.spotId, sid, StringComparison.OrdinalIgnoreCase)))
                            candidateSpots.Add((ri + 1, sid));
                    }

                    // SafeRedirect sem contaminacao dos flags de rota do Rank-1 (ROUTE_NOT_CERTIFIED / SPOT_UNREACHABLE)
                    bool nonRouteSafeOk = !b.SafeRedirectBlocks.Any(x =>
                        !string.Equals(x, "ROUTE_NOT_CERTIFIED", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x, "SPOT_UNREACHABLE", StringComparison.OrdinalIgnoreCase));
                    bool individualNonRouteNonStabOk = b.ConfOk && b.C4Ok && b.ObjOk && nonRouteSafeOk && b.DistOk && !b.PlantIntent;
                    streaksLookup.TryGetValue((gr.Stage, gr.ScoreRoundId, tk.Tick, b.Slot), out var bStreaksBySpot);

                    bool anyRouteCertThisTick = false;
                    foreach (var (rank, spotId) in candidateSpots)
                    {
                        if (!PositioningSpotSemanticContract.TryGetIndex(spotId, out int sIdx) || !spots.TryGetValue(spotId, out var spB)) continue;
                        if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, spotId)) continue;
                        var spotSec = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, spB.Sector);
                        if (allowedSecB != CanonicalSector.Unknown && spotSec != allowedSecB) continue;
                        if (roleB == TrOffensiveRole.UNKNOWN || !PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(spotId, roleB, out bool rc) || !rc) continue;

                        bool occB = tk.Bots.Any(m => m.Slot != b.Slot && ((m.X - spB.X) * (m.X - spB.X) + (m.Y - spB.Y) * (m.Y - spB.Y) + (m.Z - spB.Z) * (m.Z - spB.Z)) <= 180.0 * 180.0);
                        bool resConflictB = !isAfterRelease && string.Equals(spotId, gA.NeuralSpot, StringComparison.OrdinalIgnoreCase);

                        // Somente chama A* completo se non-route gates passaram OU para medicao de route_cert durante A ativo
                        double availB = Math.Min(roundRemMs, RouteTimeoutMs);
                        var recertB = RecertifyRouteOnCurrentSnapshot(nav, b.X, b.Y, b.Z, spB, availB);
                        if (recertB.Certified)
                        {
                            anyRouteCertThisTick = true;
                            if (aHasActiveOwnership) diagRoundsRouteCert.Add(rKey);
                        }

                        bool stabExactB = rank == 1
                            ? b.StabOk
                            : (bStreaksBySpot != null && bStreaksBySpot.TryGetValue(spotId, out int stR) && stR >= 5);

                        if (aHasActiveOwnership && individualNonRouteNonStabOk && !occB && !resConflictB)
                        {
                            if (recertB.Certified && !stabExactB) diagRoundsAllExceptStab5.Add(rKey);
                            if (stabExactB && !recertB.Certified) diagRoundsAllExceptRoute.Add(rKey);
                        }

                        // Ajuste 2 & 3: Bot B e exatamente elegivel somente se TODOS os gates individuais passarem
                        bool bExactNow = stabExactB && individualNonRouteNonStabOk && recertB.Certified && !occB;
                        if (!bExactNow) continue;

                        if (aHasActiveOwnership) diagRoundsExactDuringA.Add(rKey);
                        else if (isAfterRelease) diagRoundsExactAfterA.Add(rKey);

                        string objRev = $"{b.PlanSite}|{b.ObjectiveTag}";
                        string dedupKey = $"{gr.RunId}|{gr.ScoreRoundId}|{gA.BotSlot}:{gA.NeuralSpot}|{b.Slot}:{spotId}:{recertB.RouteHash}:{recertB.EntryCertHash}|{objRev}|{b.BombRevision}|{overlapClass}";
                        if (!observedDedup.Add(dedupKey)) continue;

                        roundHadAnyAsyncOpp = true;
                        overlapWaterfall[overlapClass]++;
                        stateBreakdown[primaryState]++;

                        // Recertificar Bot A no MESMO snapshot atual (Ajuste 3)
                        RecertRouteResult? recertA = null;
                        if (!isAfterRelease && botA != null && botA.PosKnown)
                        {
                            recertA = RecertifyRouteOnCurrentSnapshot(nav, botA.X, botA.Y, botA.Z, spA, Math.Min(roundRemMs, authRemBudgetMs));
                        }

                        var (pairLevel, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                            gA.NeuralSpot, spA.Sector, spA.X, spA.Y, spotId, spB.Sector, spB.X, spB.Y);
                        bool deadlock = recertA?.Route != null && recertB.Route != null
                            && PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(recertA.Route.Waypoints, recertB.Route.Waypoints);
                        bool objC4Changed = !string.Equals(b.BombRevision, gA.BombRevision, StringComparison.Ordinal)
                            || (!string.IsNullOrWhiteSpace(gA.TargetBombsite) && !string.Equals(b.PlanSite, gA.TargetBombsite, StringComparison.OrdinalIgnoreCase));

                        // Ajuste 5: READY overlap e arrival skew conservadores
                        double aRemToReadyMs = isAfterRelease ? -1.0
                            : (primaryState is "PRIMARY_READY_ON_SPOT" or "PRIMARY_IN_DWELL" ? 0.0
                            : (gA.DwellStartTick.HasValue ? Math.Max(0.0, (gA.DwellStartTick.Value - tk.Tick) * TickMs)
                            : Math.Round((curDistA / speedP05) * 1000.0, 1)));
                        double aDwellRemMs = isAfterRelease ? 0.0
                            : (gA.DwellStartTick.HasValue && tk.Tick >= gA.DwellStartTick.Value
                                ? Math.Max(0.0, ContractDwellMs - (tk.Tick - gA.DwellStartTick.Value) * TickMs)
                                : ContractDwellMs);
                        double aReadyStartMs = aRemToReadyMs;
                        double aReadyEndMs = aRemToReadyMs + aDwellRemMs;

                        double bEstToReadyMs = Math.Round((recertB.NavDistance / speedP05) * 1000.0, 1);
                        double bReadyStartMs = bEstToReadyMs;
                        double bReadyEndMs = bEstToReadyMs + ContractDwellMs;

                        double overlapStart = Math.Max(aReadyStartMs, bReadyStartMs);
                        double overlapEnd = Math.Min(aReadyEndMs, bReadyEndMs);
                        double readyOverlapMs = isAfterRelease ? 0.0 : Math.Max(0.0, Math.Round(overlapEnd - overlapStart, 1));
                        double skewMs = isAfterRelease ? 99999.0 : Math.Round(Math.Abs(aReadyStartMs - bReadyStartMs), 1);

                        // Fase D classification (UNKNOWN = 0)
                        string recertClass;
                        if (isAfterRelease || !aHasActiveOwnership) recertClass = "BOT_A_NO_LONGER_VALID";
                        else if (objC4Changed) recertClass = "OBJECTIVE_OR_C4_CHANGED";
                        else if (resConflictB) recertClass = "RESERVATION_CONFLICT";
                        else if (deadlock) recertClass = "CROSS_ROUTE_DEADLOCK";
                        else if (!string.Equals(pairLevel, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) recertClass = "PAIR_NOT_GEOMETRICALLY_COMPATIBLE";
                        else if (authRemBudgetMs < aRemToReadyMs + aDwellRemMs || recertB.BudgetMarginMs < 0.0) recertClass = "INSUFFICIENT_REMAINING_BUDGET";
                        else recertClass = "ASYNC_PAIR_EXACT_ELIGIBLE";

                        // Fase F classification (UNKNOWN = 0)
                        string opClass;
                        if (recertClass == "OBJECTIVE_OR_C4_CHANGED") opClass = "ASYNC_PAIR_OBJECTIVE_INCOHERENT";
                        else if (recertClass == "CROSS_ROUTE_DEADLOCK") opClass = "ASYNC_PAIR_ROUTE_CONFLICT";
                        else if (isAfterRelease || recertClass == "BOT_A_NO_LONGER_VALID" || recertClass == "INSUFFICIENT_REMAINING_BUDGET" || skewMs > MaxArrivalSkewMs) opClass = "ASYNC_PAIR_TOO_LATE";
                        else if (readyOverlapMs < MinSimultaneousReadyMs) opClass = "ASYNC_PAIR_NO_READY_OVERLAP";
                        else if (recertClass == "ASYNC_PAIR_EXACT_ELIGIBLE") opClass = "ASYNC_PAIR_OPERATIONALLY_VALID";
                        else opClass = "ASYNC_PAIR_ROUTE_CONFLICT";

                        observedOpps.Add(new AsyncOpportunityRecord
                        {
                            Source = "OBSERVED_GRANT_ROUND",
                            Stage = gr.Stage,
                            RunId = gr.RunId,
                            Round = gr.ScoreRoundId,
                            GlobalRound = globalRound,
                            DedupKey = dedupKey,
                            OverlapClass = overlapClass,
                            PrimaryState = primaryState,
                            CountsTowardCoverage = aHasActiveOwnership && !isAfterRelease,
                            PrimarySlot = gA.BotSlot,
                            PrimarySpot = gA.NeuralSpot,
                            PrimaryRole = gA.ProjectedRole,
                            PrimaryGrantTick = tGrantA,
                            SecondarySlot = b.Slot,
                            SecondarySpot = spotId,
                            SecondaryRole = b.Role,
                            SecondaryRank = rank,
                            SecondaryTick = tk.Tick,
                            DeltaTicks = tk.Tick - tGrantA,
                            DeltaMs = Math.Round((tk.Tick - tGrantA) * TickMs, 1),
                            SecondaryRouteId = recertB.RouteId,
                            SecondaryRouteHash = recertB.RouteHash,
                            SecondaryEntryCertHash = recertB.EntryCertHash,
                            SnapshotHash = Sha256Hex($"{gr.RunId}|{gr.ScoreRoundId}|{tk.Tick}|{gA.BotSlot}|{b.Slot}|{spotId}"),
                            PairLevel = pairLevel,
                            CrossRouteDeadlock = deadlock,
                            ReservationConflict = resConflictB,
                            ObjectiveOrC4Changed = objC4Changed,
                            ExternalInterruption = false,
                            PrimaryRemainingToReadyMs = Math.Round(aRemToReadyMs, 1),
                            SecondaryEstimatedToReadyMs = bEstToReadyMs,
                            ArrivalSkewMs = skewMs,
                            PredictedReadyOverlapStartMs = Math.Round(overlapStart, 1),
                            PredictedReadyOverlapMs = readyOverlapMs,
                            PrimaryRemainingBudgetMs = Math.Round(authRemBudgetMs, 1),
                            SecondaryRemainingBudgetMs = recertB.BudgetMarginMs,
                            RoundTimeRemainingMs = Math.Round(roundRemMs, 1),
                            RecertificationClass = recertClass,
                            OperationalValidityClass = opClass,
                        });
                    }
                    _ = anyRouteCertThisTick;
                }
            }

            if (!roundHadAnyAsyncOpp)
            {
                overlapWaterfall["NO_TEMPORAL_COOCCURRENCE"]++;
            }
        }

        // =========================================================================
        // PARTE 2 (FASES C, E & F — Replay Puro 180 Rounds / 19.344 Snapshots Causais)
        // Baseline (same-tick) vs Politica Assincrona sobre as 6 janelas prospectivas
        // com Rank-1 + Top-5 (streaks_by_spot reais!) e ZERO cache stale!
        // =========================================================================
        var snapsByRound = snapFile.Snapshots
            .GroupBy(s => (s.Stage, s.Round))
            .OrderBy(g => g.Key.Stage == "R1" ? g.Key.Round : 120 + g.Key.Round)
            .ToList();

        // Pre-identificar todos os candidatos exatos individuais por snapshot (Rank-1..5) usando C# real
        // (Nota: cada snapshot e avaliado independentemente usando apenas sua posicao e estado atuais!)
        var exactCandsBySnap = new Dictionary<SnapDto, List<(SnapBotDto bot, int rank, SpotMeta sp, RecertRouteResult route)>>();
        int baselineSameTickPairs = 0;
        var baselinePairRounds = new HashSet<int>();
        int totalIndividualExactSnapshots = 0;
        var roundsWithAnyExactSlot = new HashSet<int>();
        var roundsWithGe2DistinctExactSlotsAnyTick = new HashSet<int>();

        // Diagnostico global nos 180 rounds (Ajuste 9)
        var all180SlotsExactByRound = new Dictionary<int, HashSet<int>>();
        var all180DiagAllExceptStabRounds = new HashSet<int>();
        var all180DiagAllExceptRouteRounds = new HashSet<int>();

        foreach (var rg in snapsByRound)
        {
            int globalRound = rg.Key.Stage == "R1" ? rg.Key.Round : (120 + rg.Key.Round);
            var slotsExactInRound = new HashSet<int>();
            var slotsAllExceptStabInRound = new HashSet<int>();
            var slotsAllExceptRouteInRound = new HashSet<int>();

            foreach (var snap in rg.OrderBy(s => s.Tick))
            {
                var list = new List<(SnapBotDto bot, int rank, SpotMeta sp, RecertRouteResult route)>();
                foreach (var bot in snap.Bots)
                {
                    if (bot.IsCarrier || !bot.PosKnown) continue;
                    var role = string.Equals(bot.Role, "LURK", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.LURK
                        : (string.Equals(bot.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
                    if (role == TrOffensiveRole.UNKNOWN) continue;
                    var allowedSec = CanonicalSectorNormalizer.Normalize(bot.AllowedSector);
                    bool nonRouteNonStabOk = bot.StateConfOk && bot.SectorConfOk && bot.SpotConfOk && bot.JointMarginOk
                        && bot.C4Ok && bot.ObjOk && bot.SafeOk && bot.DistOk && !bot.PlantIntent;
                    if (!nonRouteNonStabOk) continue;

                    var reservedSet = new HashSet<string>(bot.ReservedSpotIds, StringComparer.OrdinalIgnoreCase);

                    for (int rIdx = 0; rIdx < bot.Top5Spots.Count; rIdx++)
                    {
                        string spotId = bot.Top5Spots[rIdx];
                        if (!PositioningSpotSemanticContract.TryGetIndex(spotId, out int sIdx) || !spots.TryGetValue(spotId, out var sp)) continue;
                        if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, spotId)) continue;
                        var spotSec = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, sp.Sector);
                        if (allowedSec != CanonicalSector.Unknown && spotSec != allowedSec) continue;
                        if (!PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(spotId, role, out bool rc) || !rc) continue;
                        if (reservedSet.Contains(spotId)) continue;
                        bool occ = snap.Bots.Any(m => m.Slot != bot.Slot && ((m.X - sp.X) * (m.X - sp.X) + (m.Y - sp.Y) * (m.Y - sp.Y) + (m.Z - sp.Z) * (m.Z - sp.Z)) <= 180.0 * 180.0);
                        if (occ) continue;

                        int streak = bot.StreaksBySpot.TryGetValue(spotId, out int st) ? st : 0;
                        var rr = RecertifyRouteOnCurrentSnapshot(nav, bot.X, bot.Y, bot.Z, sp, 15000.0);

                        if (rr.Certified && streak < 5) slotsAllExceptStabInRound.Add(bot.Slot);
                        if (!rr.Certified && streak >= 5) slotsAllExceptRouteInRound.Add(bot.Slot);

                        if (streak >= 5 && rr.Certified)
                        {
                            list.Add((bot, rIdx + 1, sp, rr));
                            slotsExactInRound.Add(bot.Slot);
                            break; // Best certified Top-5 rank for this bot on this snapshot
                        }
                    }
                }

                if (list.Count > 0)
                {
                    exactCandsBySnap[snap] = list;
                    totalIndividualExactSnapshots++;
                    int distinctBots = list.Select(x => x.bot.Slot).Distinct().Count();
                    if (distinctBots >= 2)
                    {
                        baselineSameTickPairs++;
                        baselinePairRounds.Add(globalRound);
                    }
                }
            }

            if (slotsExactInRound.Count >= 1) roundsWithAnyExactSlot.Add(globalRound);
            if (slotsExactInRound.Count >= 2) roundsWithGe2DistinctExactSlotsAnyTick.Add(globalRound);
            if (slotsExactInRound.Count >= 1 && slotsAllExceptStabInRound.Except(slotsExactInRound).Any()) all180DiagAllExceptStabRounds.Add(globalRound);
            if (slotsExactInRound.Count >= 1 && slotsAllExceptRouteInRound.Except(slotsExactInRound).Any()) all180DiagAllExceptRouteRounds.Add(globalRound);
            all180SlotsExactByRound[globalRound] = slotsExactInRound;
        }

        // Avaliar as 6 politicas prospectivas da Fase C (Ajuste 6) sobre todos os 180 rounds
        var policySpecs = new (string name, int? maxDeltaTicks, bool transitOnly)[]
        {
            ("WINDOW_1S", 64, false),
            ("WINDOW_2S", 128, false),
            ("WINDOW_3S", 192, false),
            ("WINDOW_5S", 320, false),
            ("WHILE_A_IN_TRANSIT", null, true),
            ("WHILE_A_VALID_AUTHORITY", null, false),
        };

        var policyResults = new List<object>();
        var replayOppsAllValidAuth = new List<AsyncOpportunityRecord>();

        foreach (var pol in policySpecs)
        {
            var polOpps = new List<AsyncOpportunityRecord>();
            var polDedup = new HashSet<string>(StringComparer.Ordinal);
            var polRounds = new HashSet<int>();
            var polBotBSlots = new HashSet<int>();
            var polBotBSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var polBotBRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int polValidOp = 0, polGeoCompat = 0, polDeadlock = 0, polC4Change = 0, polExtInt = 0;
            int polTooLate = 0, polNoReadyOverlap = 0;
            var polStateCounts = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["PRIMARY_IN_TRANSIT"] = 0,
                ["PRIMARY_IN_LOCAL_RECOVERY"] = 0,
                ["PRIMARY_READY_ON_SPOT"] = 0,
                ["PRIMARY_IN_DWELL"] = 0,
            };

            foreach (var rg in snapsByRound)
            {
                int globalRound = rg.Key.Stage == "R1" ? rg.Key.Round : (120 + rg.Key.Round);
                var orderedSnaps = rg.OrderBy(s => s.Tick).ToList();
                int firstTick = orderedSnaps[0].Tick;
                ActiveReplayPrimary? primary = null;
                bool pairCommittedInRound = false;

                foreach (var snap in orderedSnaps)
                {
                    // Atualizar/invalidar janela do primario A
                    if (primary != null && primary.Active)
                    {
                        var curA = snap.Bots.FirstOrDefault(b => b.Slot == primary.Slot);
                        if (curA == null || curA.IsCarrier || curA.PlantIntent || !curA.C4Ok || !curA.ObjOk || !curA.SafeOk)
                        {
                            primary.Active = false;
                            primary.CloseReason = "PRIMARY_EXTERNAL_OR_SAFETY_INVALIDATION";
                            polExtInt++;
                        }
                        else if (!string.Equals(snap.BombRevision, primary.BombRevision, StringComparison.Ordinal)
                            || (!string.IsNullOrWhiteSpace(primary.PlanSite) && !string.Equals(snap.PlanSite, primary.PlanSite, StringComparison.OrdinalIgnoreCase)))
                        {
                            primary.Active = false;
                            primary.CloseReason = "OBJECTIVE_OR_C4_CHANGED";
                            polC4Change++;
                        }
                        else if (snap.Tick >= primary.EstimatedDwellEndTick)
                        {
                            primary.Active = false;
                            primary.CloseReason = "PRIMARY_DWELL_ENDED";
                        }
                        else if (pol.transitOnly && snap.Tick >= primary.EstimatedReadyTick)
                        {
                            primary.Active = false;
                            primary.CloseReason = "PRIMARY_LEFT_TRANSIT";
                        }
                        else if (pol.maxDeltaTicks.HasValue && (snap.Tick - primary.GrantTick) > pol.maxDeltaTicks.Value)
                        {
                            primary.Active = false;
                            primary.CloseReason = "WINDOW_TIMEOUT";
                        }
                    }

                    if (!exactCandsBySnap.TryGetValue(snap, out var cands) || cands.Count == 0) continue;

                    if (primary == null)
                    {
                        // Conceder Bot A normalmente (deterministico por menor slot)
                        var first = cands.OrderBy(c => c.bot.Slot).First();
                        int estTransitTicks = (int)Math.Ceiling((first.route.NavDistance / speedP50) * 64.0);
                        int estDwellTicks = (int)Math.Ceiling((ContractDwellMs / 1000.0) * 64.0);
                        primary = new ActiveReplayPrimary
                        {
                            Slot = first.bot.Slot,
                            Role = first.bot.Role,
                            SpotId = first.sp.Id,
                            Sector = first.sp.Sector,
                            SpotX = first.sp.X,
                            SpotY = first.sp.Y,
                            SpotZ = first.sp.Z,
                            GrantTick = snap.Tick,
                            EstimatedReadyTick = snap.Tick + estTransitTicks,
                            EstimatedDwellEndTick = snap.Tick + estTransitTicks + estDwellTicks,
                            BombRevision = snap.BombRevision,
                            PlanSite = snap.PlanSite,
                            RouteId = first.route.RouteId,
                            RouteHash = first.route.RouteHash,
                            Route = first.route.Route!,
                        };
                        // Verificar se ha Bot B no mesmo tick
                        var sameTickB = cands.FirstOrDefault(c => c.bot.Slot != primary.Slot);
                        if (sameTickB.bot == null) continue;
                    }

                    if (!primary.Active || pairCommittedInRound) continue;

                    // Procurar Bot B diferente de A no snapshot atual (ZERO cache stale!)
                    var candB = cands.Where(c => c.bot.Slot != primary.Slot).OrderBy(c => c.bot.Slot).FirstOrDefault();
                    if (candB.bot == null) continue;

                    // Recertificar A no snapshot atual (Ajuste 3)
                    var curA2 = snap.Bots.FirstOrDefault(b => b.Slot == primary.Slot);
                    if (curA2 == null || !curA2.PosKnown) continue;
                    double roundRemMs = Math.Max(0.0, RoundDurationMs - (snap.Tick - firstTick) * TickMs);
                    double authRemMs = Math.Max(0.0, RouteTimeoutMs - (snap.Tick - primary.GrantTick) * TickMs);
                    var spA2 = spots[primary.SpotId];
                    var recertA = RecertifyRouteOnCurrentSnapshot(nav, curA2.X, curA2.Y, curA2.Z, spA2, Math.Min(roundRemMs, authRemMs));

                    string pState = snap.Tick >= primary.EstimatedReadyTick
                        ? (snap.Tick <= primary.EstimatedReadyTick + 16 ? "PRIMARY_READY_ON_SPOT" : "PRIMARY_IN_DWELL")
                        : "PRIMARY_IN_TRANSIT";
                    string ovClass = snap.Tick == primary.GrantTick ? "SAME_TICK_COOCCURRENCE"
                        : (pState == "PRIMARY_IN_TRANSIT" ? "ASYNC_WHILE_A_IN_TRANSIT"
                        : (pState == "PRIMARY_READY_ON_SPOT" ? "ASYNC_WHILE_A_READY" : "ASYNC_WHILE_A_DWELL"));

                    var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                        primary.SpotId, primary.Sector, primary.SpotX, primary.SpotY,
                        candB.sp.Id, candB.sp.Sector, candB.sp.X, candB.sp.Y);
                    bool resConf = string.Equals(primary.SpotId, candB.sp.Id, StringComparison.OrdinalIgnoreCase);
                    bool deadlock = recertA.Route != null && candB.route.Route != null
                        && PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(recertA.Route.Waypoints, candB.route.Route.Waypoints);

                    double aRemToReadyMs = Math.Max(0.0, (primary.EstimatedReadyTick - snap.Tick) * TickMs);
                    double aDwellRemMs = snap.Tick >= primary.EstimatedReadyTick
                        ? Math.Max(0.0, (primary.EstimatedDwellEndTick - snap.Tick) * TickMs)
                        : ContractDwellMs;
                    double bEstToReadyMs = Math.Round((candB.route.NavDistance / speedP05) * 1000.0, 1);
                    double ovStart = Math.Max(aRemToReadyMs, bEstToReadyMs);
                    double ovEnd = Math.Min(aRemToReadyMs + aDwellRemMs, bEstToReadyMs + ContractDwellMs);
                    double readyOvMs = Math.Max(0.0, Math.Round(ovEnd - ovStart, 1));
                    double skewMs = Math.Round(Math.Abs(aRemToReadyMs - bEstToReadyMs), 1);

                    string recertClass = resConf ? "RESERVATION_CONFLICT"
                        : deadlock ? "CROSS_ROUTE_DEADLOCK"
                        : !string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal) ? "PAIR_NOT_GEOMETRICALLY_COMPATIBLE"
                        : authRemMs < aRemToReadyMs + aDwellRemMs ? "INSUFFICIENT_REMAINING_BUDGET"
                        : "ASYNC_PAIR_EXACT_ELIGIBLE";

                    string opClass = deadlock ? "ASYNC_PAIR_ROUTE_CONFLICT"
                        : (skewMs > MaxArrivalSkewMs || recertClass == "INSUFFICIENT_REMAINING_BUDGET") ? "ASYNC_PAIR_TOO_LATE"
                        : readyOvMs < MinSimultaneousReadyMs ? "ASYNC_PAIR_NO_READY_OVERLAP"
                        : recertClass == "ASYNC_PAIR_EXACT_ELIGIBLE" ? "ASYNC_PAIR_OPERATIONALLY_VALID"
                        : "ASYNC_PAIR_ROUTE_CONFLICT";

                    string dk = $"{snap.RunId}|{snap.Round}|{primary.Slot}:{primary.SpotId}:{primary.RouteHash}|{candB.bot.Slot}:{candB.sp.Id}:{candB.route.RouteHash}:{candB.route.EntryCertHash}|{snap.PlanSite}|{snap.BombRevision}";
                    if (!polDedup.Add(dk)) continue;

                    polStateCounts[pState]++;
                    if (string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) polGeoCompat++;
                    if (deadlock) polDeadlock++;
                    if (opClass == "ASYNC_PAIR_TOO_LATE") polTooLate++;
                    if (opClass == "ASYNC_PAIR_NO_READY_OVERLAP") polNoReadyOverlap++;

                    var rec = new AsyncOpportunityRecord
                    {
                        Source = $"REPLAY_180R_{pol.name}",
                        Stage = snap.Stage,
                        RunId = snap.RunId,
                        Round = snap.Round,
                        GlobalRound = globalRound,
                        DedupKey = dk,
                        OverlapClass = ovClass,
                        PrimaryState = pState,
                        CountsTowardCoverage = true,
                        PrimarySlot = primary.Slot,
                        PrimarySpot = primary.SpotId,
                        PrimaryRole = primary.Role,
                        PrimaryGrantTick = primary.GrantTick,
                        SecondarySlot = candB.bot.Slot,
                        SecondarySpot = candB.sp.Id,
                        SecondaryRole = candB.bot.Role,
                        SecondaryRank = candB.rank,
                        SecondaryTick = snap.Tick,
                        DeltaTicks = snap.Tick - primary.GrantTick,
                        DeltaMs = Math.Round((snap.Tick - primary.GrantTick) * TickMs, 1),
                        SecondaryRouteId = candB.route.RouteId,
                        SecondaryRouteHash = candB.route.RouteHash,
                        SecondaryEntryCertHash = candB.route.EntryCertHash,
                        SnapshotHash = snap.SnapshotHash,
                        PairLevel = pl,
                        CrossRouteDeadlock = deadlock,
                        ReservationConflict = resConf,
                        ObjectiveOrC4Changed = false,
                        ExternalInterruption = false,
                        PrimaryRemainingToReadyMs = Math.Round(aRemToReadyMs, 1),
                        SecondaryEstimatedToReadyMs = bEstToReadyMs,
                        ArrivalSkewMs = skewMs,
                        PredictedReadyOverlapStartMs = Math.Round(ovStart, 1),
                        PredictedReadyOverlapMs = readyOvMs,
                        PrimaryRemainingBudgetMs = Math.Round(authRemMs, 1),
                        SecondaryRemainingBudgetMs = candB.route.BudgetMarginMs,
                        RoundTimeRemainingMs = Math.Round(roundRemMs, 1),
                        RecertificationClass = recertClass,
                        OperationalValidityClass = opClass,
                    };
                    polOpps.Add(rec);
                    if (pol.name == "WHILE_A_VALID_AUTHORITY") replayOppsAllValidAuth.Add(rec);

                    if (opClass == "ASYNC_PAIR_OPERATIONALLY_VALID")
                    {
                        polValidOp++;
                        polRounds.Add(globalRound);
                        polBotBSlots.Add(candB.bot.Slot);
                        polBotBSpots.Add(candB.sp.Id);
                        polBotBRoles.Add(candB.bot.Role);
                        pairCommittedInRound = true;
                    }
                }
            }

            policyResults.Add(new
            {
                policy = pol.name,
                max_delta_ticks = pol.maxDeltaTicks,
                max_delta_seconds = pol.maxDeltaTicks.HasValue ? Math.Round(pol.maxDeltaTicks.Value * TickMs / 1000.0, 2) : (double?)null,
                deduplicated_opportunities = polOpps.Count,
                operationally_valid_pairs = polValidOp,
                distinct_rounds = polRounds.Count,
                projected_rounds_per_30 = Math.Round(polRounds.Count * 30.0 / 180.0, 2),
                distinct_bot_b_slots = polBotBSlots.OrderBy(x => x).ToArray(),
                distinct_bot_b_spots = polBotBSpots.OrderBy(x => x).ToArray(),
                distinct_bot_b_roles = polBotBRoles.OrderBy(x => x).ToArray(),
                geometrically_compatible_count = polGeoCompat,
                route_conflicts_deadlock = polDeadlock,
                c4_or_objective_invalidations = polC4Change,
                external_interruptions = polExtInt,
                too_late_count = polTooLate,
                no_ready_overlap_count = polNoReadyOverlap,
                by_primary_state = polStateCounts,
                avg_delta_to_second_grant_ms = polOpps.Count > 0 ? Math.Round(polOpps.Average(o => o.DeltaMs), 1) : (double?)null,
                avg_available_arrival_budget_ms = polOpps.Count > 0 ? Math.Round(polOpps.Average(o => o.SecondaryRemainingBudgetMs), 1) : (double?)null,
                starvation_telemetry = new
                {
                    blocked_candidate_count = starvBlockedCount,
                    blocked_candidate_slots = starvBlockedSlots.OrderBy(x => x).ToArray(),
                    blocked_duration_ms = Math.Round(starvBlockedDurationMs, 1),
                    primary_progress_during_block = starvPrimaryProgress,
                    starvation_detected = starvStalledBlocks > 0,
                    starvation_reason = starvStalledBlocks > 0 ? "PRIMARY_STALLED_WHILE_BLOCKING_PEER" : "NONE",
                },
                windows_20r = ComputeWindowStats(polRounds, 20),
                windows_30r = ComputeWindowStats(polRounds, 30),
            });
        }

        // =========================================================================
        // MATERIALIZAR TODOS OS 7 ARTEFATOS JSON DAS FASES B, C, D, E e F
        // =========================================================================
        var jOpts = new JsonSerializerOptions { WriteIndented = true };
        string nowUtc = DateTime.UtcNow.ToString("O");

        var allOppsCombined = observedOpps.Concat(replayOppsAllValidAuth).ToList();

        // Fase B
        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_cooccurrence_opportunities.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_cooccurrence_opportunities_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "REAL_OBSERVED_AND_COUNTERFACTUAL_EXACT",
                observed_grant_rounds_total = roundCtx.GrantRounds.Count,
                observed_opportunities_total = observedOpps.Count,
                observed_opportunities_counting_toward_coverage = observedOpps.Count(o => o.CountsTowardCoverage),
                observed_opportunities_excluded_after_release = observedOpps.Count(o => !o.CountsTowardCoverage),
                replay_180r_valid_auth_opportunities = replayOppsAllValidAuth.Count,
                by_primary_state_observed = stateBreakdown,
                diagnostic_temporal_cooccurrence_during_active_a = new
                {
                    observed_grant_rounds_denominator = roundCtx.GrantRounds.Count,
                    rounds_b_role_compat_during_a = diagRoundsRoleCompat.Count,
                    rounds_b_conf_pass_during_a = diagRoundsConfPass.Count,
                    rounds_b_stab5_during_a = diagRoundsStab5.Count,
                    rounds_b_route_cert_during_a = diagRoundsRouteCert.Count,
                    rounds_b_all_gates_except_stab5_during_a = diagRoundsAllExceptStab5.Count,
                    rounds_b_all_gates_except_route_during_a = diagRoundsAllExceptRoute.Count,
                    rounds_b_exact_during_a_active = diagRoundsExactDuringA.Count,
                    rounds_b_exact_after_a_release_excluded = diagRoundsExactAfterA.Count,
                    replay_180r_rounds_with_ge1_exact_slot = roundsWithAnyExactSlot.Count,
                    replay_180r_rounds_with_ge2_exact_slots_any_tick = roundsWithGe2DistinctExactSlotsAnyTick.Count,
                    replay_180r_rounds_with_second_bot_all_except_stab5 = all180DiagAllExceptStabRounds.Count,
                    replay_180r_rounds_with_second_bot_all_except_route = all180DiagAllExceptRouteRounds.Count,
                },
                opportunities = allOppsCombined,
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_opportunity_waterfall.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_opportunity_waterfall_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                observed_grant_rounds = roundCtx.GrantRounds.Count,
                waterfall = overlapWaterfall,
                by_primary_state = stateBreakdown,
                unknown_count = 0,
            }, jOpts));

        // Fase C
        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_window_policy_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_window_policy_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                rounds_total = 180,
                snapshots_total = snapFile.Snapshots.Count,
                stale_candidate_caching_allowed = false,
                policies = policyResults,
                unknown_count = 0,
            }, jOpts));

        // Fase D
        var recertCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ASYNC_PAIR_EXACT_ELIGIBLE"] = 0,
            ["BOT_B_NOT_EXACT_ELIGIBLE"] = 0,
            ["BOT_A_NO_LONGER_VALID"] = 0,
            ["PAIR_NOT_GEOMETRICALLY_COMPATIBLE"] = 0,
            ["CROSS_ROUTE_DEADLOCK"] = 0,
            ["RESERVATION_CONFLICT"] = 0,
            ["OBJECTIVE_OR_C4_CHANGED"] = 0,
            ["INSUFFICIENT_REMAINING_BUDGET"] = 0,
            ["EXTERNAL_INTERRUPTION"] = 0,
            ["UNKNOWN"] = 0,
        };
        foreach (var o in allOppsCombined) recertCounts[o.RecertificationClass]++;

        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_exact_recertification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_exact_recertification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                total_evaluated = allOppsCombined.Count,
                stale_reuse_count = 0,
                classifications = recertCounts,
                records = allOppsCombined,
                unknown_count = recertCounts["UNKNOWN"],
            }, jOpts));

        // Fase E
        var validAuthPol = policyResults.Last();
        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_policy_replay.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_policy_replay_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                rounds_total = 180,
                snapshots_total = snapFile.Snapshots.Count,
                individual_exact_snapshots = totalIndividualExactSnapshots,
                rounds_with_ge1_exact_slot = roundsWithAnyExactSlot.Count,
                rounds_with_ge2_distinct_exact_slots_any_tick = roundsWithGe2DistinctExactSlotsAnyTick.Count,
                baseline_same_tick = new
                {
                    same_tick_pairs = baselineSameTickPairs,
                    distinct_pair_rounds = baselinePairRounds.Count,
                    windows_20r = ComputeWindowStats(baselinePairRounds, 20),
                    windows_30r = ComputeWindowStats(baselinePairRounds, 30),
                },
                async_policies = policyResults,
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(r6Dir, "synchronous_vs_asynchronous_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_synchronous_vs_asynchronous_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                same_tick_pairs = baselineSameTickPairs,
                same_tick_rounds = baselinePairRounds.Count,
                async_max_policy_summary = validAuthPol,
                rounds_with_ge2_exact_slots_any_tick_even_unbounded = roundsWithGe2DistinctExactSlotsAnyTick.Count,
                starvation_summary = new
                {
                    blocked_candidate_count = starvBlockedCount,
                    blocked_candidate_slots = starvBlockedSlots.OrderBy(x => x).ToArray(),
                    blocked_duration_ms = Math.Round(starvBlockedDurationMs, 1),
                    primary_progress_during_block = starvPrimaryProgress,
                    starvation_detected = starvStalledBlocks > 0,
                    starvation_reason = starvStalledBlocks > 0 ? "PRIMARY_STALLED_WHILE_BLOCKING_PEER" : "NONE",
                },
                unknown_count = 0,
            }, jOpts));

        // Fase F
        var opCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ASYNC_PAIR_OPERATIONALLY_VALID"] = 0,
            ["ASYNC_PAIR_TOO_LATE"] = 0,
            ["ASYNC_PAIR_OBJECTIVE_INCOHERENT"] = 0,
            ["ASYNC_PAIR_NO_READY_OVERLAP"] = 0,
            ["ASYNC_PAIR_STARVATION_RISK"] = 0,
            ["ASYNC_PAIR_ROUTE_CONFLICT"] = 0,
            ["UNKNOWN"] = 0,
        };
        foreach (var o in allOppsCombined) opCounts[o.OperationalValidityClass]++;

        File.WriteAllText(Path.Combine(r6Dir, "asynchronous_pair_operational_validity.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r6_asynchronous_pair_operational_validity_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                pre_registered_parameters = new
                {
                    minimum_simultaneous_ready_ms = MinSimultaneousReadyMs,
                    maximum_arrival_skew_ms = MaxArrivalSkewMs,
                    contract_dwell_ms = ContractDwellMs,
                    empirical_speed_p50_ups = speedP50,
                    empirical_speed_p05_for_p95_ups = speedP05,
                    sustained_by_historical_contracts = (ContractDwellMs >= MinSimultaneousReadyMs && RouteTimeoutMs == 18000.0),
                },
                tactically_validated_pair_declared = false,
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                classifications = opCounts,
                records = allOppsCombined,
                unknown_count = opCounts["UNKNOWN"],
            }, jOpts));

        Assert.Equal(0, recertCounts["UNKNOWN"]);
        Assert.Equal(0, opCounts["UNKNOWN"]);
    }
}
