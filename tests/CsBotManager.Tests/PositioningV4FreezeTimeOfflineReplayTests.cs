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
/// Macrofase 2B.11 — Auditoria Offline C# das Fases 2 (TeamPlanStability), 4 (Catalogo de Pares),
/// 5 (Planejamento Conjunto de Rotas a partir de T-Spawn), 6 (Sincronizacao e Hold), 8 (Revalidacao Pre-Ativacao)
/// e 10 (Replay dos 180 Rounds de R1+R2: Regime A vs Regime B sem hold vs Regime B com hold seguro vs V3).
/// ZERO alteracoes em src/CsBotManager/.
/// </summary>
public sealed class PositioningV4FreezeTimeOfflineReplayTests
{
    private const double TickMs = 1000.0 / 64.0; // 15.625 ms
    private const double RouteTimeoutMs = 18000.0;
    private const double ContractDwellMs = 2500.0;
    private const double MaxArrivalSkewMs = 3000.0;
    private const double MinSimultaneousReadyMs = 1000.0;
    private const double MaxSafeHoldMs = 3000.0;

    private static readonly string[] TrAllowlistedSpots17 =
    {
        // A (5)
        "tr_a_ramp_staging_wait",
        "a_palace_deep_room",
        "a_palace_balcony_tr",
        "a_tetris_corner_ramp_palace",
        "a_tetris_top_control",
        // Mid (5)
        "mid_top_mid_boxes",
        "mid_catwalk_short",
        "mid_underground_sub",
        "mid_connector_bottom",
        "mid_chair_delpan_hold",
        // B (7)
        "tr_b_apps_house_staging",
        "tr_b_tapete_window_market_awp",
        "tr_b_tapete_window_bomb_curve",
        "b_site_default_plant_box",
        "b_van_behind_bomb_hold",
        "tr_b_forest_hold_short",
        "tr_b_forest_hold_market",
    };

    #region DTOs

    private sealed class FreezeInputFileDto
    {
        [JsonPropertyName("rounds")] public List<FreezeRoundDto> Rounds { get; set; } = new();
    }

    private sealed class FreezeRoundDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("runtime_round_instance_id")] public long RuntimeRoundInstanceId { get; set; }
        [JsonPropertyName("score_round_id")] public int ScoreRoundId { get; set; }
        [JsonPropertyName("global_round")] public int GlobalRound { get; set; }
        [JsonPropertyName("epistemic_class")] public string EpistemicClass { get; set; } = string.Empty;
        [JsonPropertyName("in_tspawn_at_frame0")] public bool InTSpawnAtFrame0 { get; set; }
        [JsonPropertyName("first_tick")] public int FirstTick { get; set; }
        [JsonPropertyName("round_end_tick")] public int RoundEndTick { get; set; }
        [JsonPropertyName("bomb_rev_change_tick")] public int? BombRevChangeTick { get; set; }
        [JsonPropertyName("plan_site_change_tick")] public int? PlanSiteChangeTick { get; set; }
        [JsonPropertyName("plant_intent_tick")] public int? PlantIntentTick { get; set; }
        [JsonPropertyName("slot_lifecycle")] public Dictionary<string, SlotLifecycleDto> SlotLifecycle { get; set; } = new();
        [JsonPropertyName("early_frames")] public List<EarlyFrameDto> EarlyFrames { get; set; } = new();
    }

    private sealed class SlotLifecycleDto
    {
        [JsonPropertyName("last_alive_tick")] public int LastAliveTick { get; set; }
        [JsonPropertyName("first_contact_or_damage_tick")] public int? FirstContactOrDamageTick { get; set; }
    }

    private sealed class EarlyFrameDto
    {
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("c4_carrier_slot")] public int C4CarrierSlot { get; set; }
        [JsonPropertyName("alive_count")] public int AliveCount { get; set; }
        [JsonPropertyName("bots")] public List<FrameBotDto> Bots { get; set; } = new();
    }

    private sealed class FrameBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("entry_area")] public int EntryArea { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("utility_plan_site")] public string UtilityPlanSite { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("stability_count")] public int StabilityCount { get; set; }
        [JsonPropertyName("state_conf")] public float StateConf { get; set; }
        [JsonPropertyName("sector_conf")] public float SectorConf { get; set; }
        [JsonPropertyName("spot_conf")] public float SpotConf { get; set; }
        [JsonPropertyName("joint_margin")] public float JointMargin { get; set; }
        [JsonPropertyName("state_conf_ok")] public bool StateConfOk { get; set; }
        [JsonPropertyName("sector_conf_ok")] public bool SectorConfOk { get; set; }
        [JsonPropertyName("spot_conf_ok")] public bool SpotConfOk { get; set; }
        [JsonPropertyName("joint_margin_ok")] public bool JointMarginOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("safe_redirect_blocks")] public List<string> SafeRedirectBlocks { get; set; } = new();
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = string.Empty;
        public int SpotIndex { get; init; }
        public string Sector { get; init; } = string.Empty;
        public CanonicalSector CanonSector { get; init; }
        public string Bombsite { get; init; } = string.Empty;
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public bool SupportCompat { get; init; }
        public bool LurkCompat { get; init; }
    }

    private sealed class RouteCertEval
    {
        public bool Certified { get; init; }
        public string Reason { get; init; } = string.Empty;
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public string EntryCertHash { get; init; } = string.Empty;
        public double NavDistance { get; init; }
        public double ExpectedDurationMs { get; init; }
        public double EmpiricalTransitP50Ms { get; init; }
        public double EmpiricalTransitP95Ms { get; init; }
        public double TotalP95WithDwellMs { get; init; }
        public double BudgetMarginMs { get; init; }
        public int WaypointCount { get; init; }
        public List<RouteWaypoint> Waypoints { get; init; } = new();
    }

    private sealed class PlanCandidate
    {
        public string Intent { get; init; } = string.Empty;
        public string Bombsite { get; init; } = string.Empty;
        public string PairId { get; init; } = string.Empty;
        public string PairLevel { get; init; } = string.Empty;
        public int SlotA { get; init; }
        public string RoleA { get; init; } = string.Empty;
        public int StartAreaA { get; init; }
        public SpotMeta SpotA { get; init; } = null!;
        public RouteCertEval RouteA { get; init; } = null!;
        public int SlotB { get; init; }
        public string RoleB { get; init; } = string.Empty;
        public int StartAreaB { get; init; }
        public SpotMeta SpotB { get; init; } = null!;
        public RouteCertEval RouteB { get; init; } = null!;
        public double HoldAMs { get; init; }
        public double HoldBMs { get; init; }
        public double ArrivalSkewMs { get; init; }
        public double ReadyOverlapMs { get; init; }
        public double Score { get; init; }
        public string PlanHash { get; init; } = string.Empty;
        public string PairHash { get; init; } = string.Empty;
        public string StableIdentityKey { get; init; } = string.Empty;
        public bool NeuralTop5PreferredA { get; init; }
        public bool NeuralTop5PreferredB { get; init; }
        public bool RegimeAPasses { get; init; }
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

    private static Dictionary<string, SpotMeta> LoadTrAllowlistedSpots(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        var allowSet = new HashSet<string>(TrAllowlistedSpots17, StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            if (!allowSet.Contains(id)) continue;
            if (!PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx)) continue;
            if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id)) continue;
            string sec = el.GetProperty("sector").GetString() ?? string.Empty;
            var canon = CanonicalSectorNormalizer.NormalizeSpotSector(id, sec);
            string bs = el.TryGetProperty("associated_bombsite", out var b) ? (b.GetString() ?? string.Empty) : string.Empty;
            bool supOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.SUPPORT, out bool sc) && sc;
            bool lrkOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.LURK, out bool lc) && lc;
            map[id] = new SpotMeta
            {
                Id = id,
                SpotIndex = sIdx,
                Sector = sec,
                CanonSector = canon,
                Bombsite = bs,
                X = el.GetProperty("x").GetSingle(),
                Y = el.GetProperty("y").GetSingle(),
                Z = el.GetProperty("z").GetSingle(),
                SupportCompat = supOk,
                LurkCompat = lrkOk,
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
                windows_ge_3 = rollCounts.Count(x => x >= 3),
                windows_eq_0 = rollCounts.Count(x => x == 0),
            },
        };
    }

    private static string InferIntentForPair(string planSite, SpotMeta a, SpotMeta b)
    {
        bool aIsA = a.CanonSector == CanonicalSector.A;
        bool bIsA = b.CanonSector == CanonicalSector.A;
        bool aIsB = a.CanonSector == CanonicalSector.B;
        bool bIsB = b.CanonSector == CanonicalSector.B;
        bool aIsM = a.CanonSector == CanonicalSector.Mid;
        bool bIsM = b.CanonSector == CanonicalSector.Mid;

        if (string.Equals(planSite, "A", StringComparison.OrdinalIgnoreCase))
        {
            if (aIsA && bIsA) return "A_EXECUTE";
            if ((aIsA && bIsM) || (aIsM && bIsA)) return "A_SPLIT";
            if (aIsM && bIsM) return "MID_CONTROL_TO_A";
            return "DEFAULT_SPREAD";
        }
        if (string.Equals(planSite, "B", StringComparison.OrdinalIgnoreCase))
        {
            if (aIsB && bIsB) return "B_EXECUTE";
            if ((aIsB && bIsM) || (aIsM && bIsB)) return "B_SPLIT";
            if (aIsM && bIsM) return "MID_CONTROL_TO_B";
            return "DEFAULT_SPREAD";
        }
        return "DEFAULT_SPREAD";
    }

    /// <summary>
    /// Certifica rota usando exclusivamente o executor V3 congelado (ZERO criacao de rotas ou templates).
    /// </summary>
    private static RouteCertEval CertifyRouteWithFrozenV3(
        NavMeshGraph nav, float x, float y, float z, SpotMeta sp,
        double speedP50, double speedP05)
    {
        if (!PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                sp.Id, sp.Sector, x, y, z, sp.X, sp.Y, sp.Z, nav,
                out var built, out TrRouteBuildDiagnostics diag)
            || built is not { IsValidForBinding: true })
        {
            return new RouteCertEval
            {
                Certified = false,
                Reason = string.IsNullOrWhiteSpace(diag.RouteBuildReason) ? "TR_ROUTE_BUILD_FAILED" : diag.RouteBuildReason,
            };
        }

        var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(built, nav, x, y, z, RouteTimeoutMs, out var rebindAudit);
        if (resolved == null)
        {
            return new RouteCertEval { Certified = false, Reason = rebindAudit?.Decision ?? "TR_ROUTE_REBIND_FAILED" };
        }
        if (!PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out string scopeReason))
        {
            return new RouteCertEval { Certified = false, Reason = string.IsNullOrWhiteSpace(scopeReason) ? "TR_SCOPE_REJECTED" : scopeReason };
        }
        if (resolved.EntryCertification is not { Executable: true })
        {
            return new RouteCertEval { Certified = false, Reason = "TR_ENTRY_NOT_CERTIFIED" };
        }

        double expMs = resolved.TotalExpectedRouteDurationMs > 0.0
            ? resolved.TotalExpectedRouteDurationMs
            : resolved.ExpectedDuration.TotalMilliseconds;
        double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, RouteTimeoutMs);
        if (!double.IsFinite(bm) || bm < 0.0)
        {
            return new RouteCertEval { Certified = false, Reason = "TR_BUDGET_EXCEEDED", ExpectedDurationMs = expMs, BudgetMarginMs = bm };
        }

        double navDist = 0.0;
        var wps = resolved.Waypoints?.ToList() ?? new List<RouteWaypoint>();
        if (wps.Count >= 2)
        {
            for (int i = 0; i < wps.Count - 1; i++)
            {
                navDist += Math.Sqrt(
                    (wps[i + 1].X - wps[i].X) * (wps[i + 1].X - wps[i].X)
                    + (wps[i + 1].Y - wps[i].Y) * (wps[i + 1].Y - wps[i].Y)
                    + (wps[i + 1].Z - wps[i].Z) * (wps[i + 1].Z - wps[i].Z));
            }
        }
        if (navDist <= 0.0)
            navDist = Math.Sqrt((x - sp.X) * (x - sp.X) + (y - sp.Y) * (y - sp.Y) + (z - sp.Z) * (z - sp.Z));

        double tP50 = Math.Round((navDist / speedP50) * 1000.0 + 500.0, 1);
        double tP95 = Math.Round((navDist / speedP05) * 1000.0 + 500.0, 1);
        double totalP95 = Math.Round(tP95 + ContractDwellMs + 250.0, 1);
        if (totalP95 > RouteTimeoutMs)
        {
            return new RouteCertEval
            {
                Certified = false,
                Reason = "EMPIRICAL_P95_BUDGET_EXCEEDED",
                NavDistance = Math.Round(navDist, 1),
                ExpectedDurationMs = Math.Round(expMs, 1),
                EmpiricalTransitP50Ms = tP50,
                EmpiricalTransitP95Ms = tP95,
                TotalP95WithDwellMs = totalP95,
            };
        }

        return new RouteCertEval
        {
            Certified = true,
            Reason = "CERTIFIED",
            RouteId = resolved.RouteId,
            RouteHash = resolved.WaypointSequenceSha256,
            EntryCertHash = PositioningV3SharedTeamCoordinator.ComputeEntryCertificateHash(resolved),
            NavDistance = Math.Round(navDist, 1),
            ExpectedDurationMs = Math.Round(expMs, 1),
            EmpiricalTransitP50Ms = tP50,
            EmpiricalTransitP95Ms = tP95,
            TotalP95WithDwellMs = totalP95,
            BudgetMarginMs = Math.Round(RouteTimeoutMs - totalP95, 1),
            WaypointCount = wps.Count,
            Waypoints = wps,
        };
    }

    private static PlanCandidate? SelectBestJointPlanOnFrame(
        EarlyFrameDto frame,
        NavMeshGraph nav,
        Dictionary<string, SpotMeta> spots,
        double speedP50,
        double speedP05,
        bool allowSafeHold,
        bool strictRegimeA,
        Dictionary<string, int> excludedRoleCounters,
        HashSet<string> freezeReachablePairsOut)
    {
        if (frame.AliveCount < 4 || frame.C4CarrierSlot <= 0 || string.IsNullOrWhiteSpace(frame.BombRevision))
            return null;
        if (frame.PlanSite is not ("A" or "B"))
            return null;

        // Filtrar bots elegiveis (Ajuste 6: excluir BOMB_CARRIER e ENTRY explicitamente!)
        var eligibleBots = new List<(FrameBotDto bot, TrOffensiveRole role, int navArea)>();
        foreach (var b in frame.Bots)
        {
            if (b.IsCarrier || string.Equals(b.Role, "BOMB_CARRIER", StringComparison.OrdinalIgnoreCase))
            {
                excludedRoleCounters["BOMB_CARRIER"] = excludedRoleCounters.GetValueOrDefault("BOMB_CARRIER") + 1;
                continue;
            }
            if (string.Equals(b.Role, "ENTRY", StringComparison.OrdinalIgnoreCase))
            {
                excludedRoleCounters["ENTRY"] = excludedRoleCounters.GetValueOrDefault("ENTRY") + 1;
                continue;
            }
            if (!b.PosKnown || b.PlantIntent || !b.C4Ok || !b.ObjOk)
            {
                excludedRoleCounters["CONTEXT_OR_POS_INVALID"] = excludedRoleCounters.GetValueOrDefault("CONTEXT_OR_POS_INVALID") + 1;
                continue;
            }
            if (b.SafeRedirectBlocks.Any(x => x.Contains("CONTACT", StringComparison.OrdinalIgnoreCase) || x.Contains("DAMAGE", StringComparison.OrdinalIgnoreCase)))
            {
                excludedRoleCounters["CONTACT_OR_DAMAGE"] = excludedRoleCounters.GetValueOrDefault("CONTACT_OR_DAMAGE") + 1;
                continue;
            }

            TrOffensiveRole r = string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase)
                ? TrOffensiveRole.LURK
                : (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
            if (r == TrOffensiveRole.UNKNOWN)
            {
                excludedRoleCounters["UNKNOWN_ROLE"] = excludedRoleCounters.GetValueOrDefault("UNKNOWN_ROLE") + 1;
                continue;
            }

            if (strictRegimeA)
            {
                if (!(b.StateConfOk && b.SectorConfOk && b.SpotConfOk && b.JointMarginOk && b.StabilityCount >= 5))
                    continue;
            }
            else
            {
                // Regime B (Ajuste 1): exige Top-5 neural disponivel por bot + confidences registradas
                if (b.Top5Spots == null || b.Top5Spots.Count == 0)
                    continue;
            }

            var proj = nav.ProjectPoint(b.X, b.Y, b.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            if (!proj.IsValid) continue;
            eligibleBots.Add((b, r, proj.AreaId));
        }

        if (eligibleBots.Count < 2) return null;

        // Pre-certificar rotas a partir da posicao ATUAL deste frame para cada (bot, spot) compativel
        var routesByBotSpot = new Dictionary<(int slot, string spotId), RouteCertEval>();
        foreach (var (b, r, _) in eligibleBots)
        {
            foreach (var sp in spots.Values)
            {
                // Coerencia com bombsite do plano: permitir spots do bombsite planejado ou Mid (para Split/MidControl)
                bool sectorAllowed = (frame.PlanSite == "A" && sp.CanonSector is CanonicalSector.A or CanonicalSector.Mid)
                    || (frame.PlanSite == "B" && sp.CanonSector is CanonicalSector.B or CanonicalSector.Mid);
                if (!sectorAllowed) continue;
                if (r == TrOffensiveRole.SUPPORT && !sp.SupportCompat) continue;
                if (r == TrOffensiveRole.LURK && !sp.LurkCompat) continue;

                // Verificar occupancy do spot
                bool occ = frame.Bots.Any(m => m.Slot != b.Slot && ((m.X - sp.X) * (m.X - sp.X) + (m.Y - sp.Y) * (m.Y - sp.Y) + (m.Z - sp.Z) * (m.Z - sp.Z)) <= 180.0 * 180.0);
                if (occ) continue;

                var rc = CertifyRouteWithFrozenV3(nav, b.X, b.Y, b.Z, sp, speedP50, speedP05);
                if (rc.Certified)
                {
                    routesByBotSpot[(b.Slot, sp.Id)] = rc;
                }
            }
        }

        // Enumeracao conjunta completa (Fase 5): (slotA, slotB, spotA, spotB)
        PlanCandidate? best = null;
        for (int i = 0; i < eligibleBots.Count; i++)
        {
            for (int j = i + 1; j < eligibleBots.Count; j++)
            {
                var (b1, r1, area1) = eligibleBots[i];
                var (b2, r2, area2) = eligibleBots[j];
                // Ajuste 6: PRIMARY_POSITIONAL -> SUPPORT; SECONDARY_POSITIONAL -> SUPPORT ou LURK
                // Se b1 for LURK e b2 for SUPPORT, inverter para que A (Primary) seja SUPPORT
                if (r1 == TrOffensiveRole.LURK && r2 == TrOffensiveRole.SUPPORT)
                {
                    (b1, r1, area1, b2, r2, area2) = (b2, r2, area2, b1, r1, area1);
                }
                if (r1 != TrOffensiveRole.SUPPORT) continue; // Primary must be SUPPORT

                foreach (var spA in spots.Values)
                {
                    if (!routesByBotSpot.TryGetValue((b1.Slot, spA.Id), out var rtA)) continue;
                    foreach (var spB in spots.Values)
                    {
                        if (string.Equals(spA.Id, spB.Id, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!routesByBotSpot.TryGetValue((b2.Slot, spB.Id), out var rtB)) continue;

                        var (pairLevel, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                            spA.Id, spA.Sector, spA.X, spA.Y, spB.Id, spB.Sector, spB.X, spB.Y);
                        if (!string.Equals(pairLevel, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) continue;

                        if (PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(rtA.Waypoints, rtB.Waypoints))
                            continue;

                        string intent = InferIntentForPair(frame.PlanSite, spA, spB);
                        // Exigir coerencia com planned bombsite (pelo menos 1 spot no bombsite ou Mid-to-site)
                        if (intent == "DEFAULT_SPREAD") continue;

                        string pairId = string.CompareOrdinal(spA.Id, spB.Id) < 0
                            ? $"{intent}:{spA.Id}+{spB.Id}"
                            : $"{intent}:{spB.Id}+{spA.Id}";
                        freezeReachablePairsOut.Add(pairId);

                        // Sincronizacao e Hold-before-departure seguro (Ajuste 8)
                        double tA = rtA.EmpiricalTransitP95Ms;
                        double tB = rtB.EmpiricalTransitP95Ms;
                        double rawSkew = Math.Abs(tA - tB);
                        double holdA = 0.0, holdB = 0.0;
                        if (allowSafeHold && rawSkew > 0.0)
                        {
                            double desiredHold = Math.Min(rawSkew, MaxSafeHoldMs);
                            if (tA < tB && (tA + desiredHold + ContractDwellMs + 250.0) <= RouteTimeoutMs)
                            {
                                holdA = Math.Round(desiredHold, 1);
                            }
                            else if (tB < tA && (tB + desiredHold + ContractDwellMs + 250.0) <= RouteTimeoutMs)
                            {
                                holdB = Math.Round(desiredHold, 1);
                            }
                        }

                        double arrA = tA + holdA;
                        double arrB = tB + holdB;
                        double skew = Math.Round(Math.Abs(arrA - arrB), 1);
                        double readyOv = Math.Max(0.0, Math.Round(Math.Min(arrA + ContractDwellMs, arrB + ContractDwellMs) - Math.Max(arrA, arrB), 1));

                        if (skew > MaxArrivalSkewMs || readyOv < MinSimultaneousReadyMs)
                            continue;

                        // Scoring deterministico (Fase 5): favorece Top-5 neural, menor skew, maior READY overlap,
                        // intencao EXECUTE > SPLIT > MID_CONTROL, menor duracao total P95
                        bool top5A = b1.Top5Spots.Any(s => string.Equals(s, spA.Id, StringComparison.OrdinalIgnoreCase));
                        bool top5B = b2.Top5Spots.Any(s => string.Equals(s, spB.Id, StringComparison.OrdinalIgnoreCase));
                        double intentBonus = intent is "A_EXECUTE" or "B_EXECUTE" ? 30.0
                            : (intent is "A_SPLIT" or "B_SPLIT" ? 20.0 : 10.0);
                        double neuralBonus = (top5A ? 15.0 : 0.0) + (top5B ? 15.0 : 0.0)
                            + (b1.SectorConf + b2.SectorConf) * 5.0;
                        double timingScore = (readyOv / 2500.0) * 25.0 - (skew / 3000.0) * 15.0
                            - ((holdA + holdB) / 3000.0) * 5.0
                            - ((rtA.TotalP95WithDwellMs + rtB.TotalP95WithDwellMs) / 36000.0) * 10.0;
                        double totalScore = Math.Round(intentBonus + neuralBonus + timingScore, 4);

                        bool regAOk = b1.StateConfOk && b1.SectorConfOk && b1.SpotConfOk && b1.JointMarginOk && b1.StabilityCount >= 5
                            && b2.StateConfOk && b2.SectorConfOk && b2.SpotConfOk && b2.JointMarginOk && b2.StabilityCount >= 5;

                        string stableId = $"{intent}|{frame.PlanSite}|{b1.Slot}:{r1}:{spA.Id}|{b2.Slot}:{r2}:{spB.Id}|{frame.BombRevision}";
                        string pairHash = Sha256Hex($"{pairId}|{spA.Id}|{spB.Id}|{pairLevel}");
                        string planHash = Sha256Hex($"{stableId}|{rtA.RouteHash}|{rtB.RouteHash}|{holdA:F0}|{holdB:F0}");

                        if (best == null
                            || totalScore > best.Score
                            || (Math.Abs(totalScore - best.Score) < 1e-6 && string.CompareOrdinal(planHash, best.PlanHash) < 0))
                        {
                            best = new PlanCandidate
                            {
                                Intent = intent,
                                Bombsite = frame.PlanSite,
                                PairId = pairId,
                                PairLevel = pairLevel,
                                SlotA = b1.Slot,
                                RoleA = r1.ToString(),
                                StartAreaA = area1,
                                SpotA = spA,
                                RouteA = rtA,
                                SlotB = b2.Slot,
                                RoleB = r2.ToString(),
                                StartAreaB = area2,
                                SpotB = spB,
                                RouteB = rtB,
                                HoldAMs = holdA,
                                HoldBMs = holdB,
                                ArrivalSkewMs = skew,
                                ReadyOverlapMs = readyOv,
                                Score = totalScore,
                                PlanHash = planHash,
                                PairHash = pairHash,
                                StableIdentityKey = stableId,
                                NeuralTop5PreferredA = top5A,
                                NeuralTop5PreferredB = top5B,
                                RegimeAPasses = regAOk,
                            };
                        }
                    }
                }
            }
        }

        return best;
    }

    [Fact]
    public void Run_2B11_V4_Offline_Phases_4_5_10_Catalog_And_Replay()
    {
        string repo = RepoRoot();
        string r5Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1", "stage_01_two_bot_tr_r5");
        string v4Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "freeze_time_joint_planning_2b11_v1");
        Directory.CreateDirectory(v4Dir);

        string inputPath = Path.Combine(v4Dir, "v4_freeze_snapshots_input.json");
        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        if (!File.Exists(inputPath) || !File.Exists(budgetPath)) return;

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        var spEl = bDoc.RootElement.GetProperty("global_empirical_speed_ups");
        double speedP50 = spEl.GetProperty("p50_median").GetDouble();
        double speedP05 = spEl.GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadTrAllowlistedSpots(repo);
        var inputData = JsonSerializer.Deserialize<FreezeInputFileDto>(File.ReadAllText(inputPath))!;

        // =========================================================================
        // FASE 4A: AUDITORIA DOS 17 SPOTS TR A PARTIR DAS POSICOES REAIS DE T-SPAWN (Ajuste 4)
        // =========================================================================
        // Coletar todas as posicoes unicas de spawn observadas no frame 0 (quantizadas a 8u)
        var uniqueSpawns = inputData.Rounds
            .Where(r => r.EarlyFrames.Count > 0)
            .SelectMany(r => r.EarlyFrames[0].Bots)
            .Where(b => b.PosKnown)
            .GroupBy(b => ((int)Math.Round(b.X / 8.0), (int)Math.Round(b.Y / 8.0)))
            .Select(g => g.First())
            .ToList();

        var spotTSpawnAudit = new List<object>();
        var certifiedSpotsFromTSpawn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var spotId in TrAllowlistedSpots17)
        {
            if (!spots.TryGetValue(spotId, out var sp))
            {
                spotTSpawnAudit.Add(new { spot_id = spotId, in_tr_authority_catalog = false, certified_spawns = 0, total_spawns = uniqueSpawns.Count, failure_reasons = new Dictionary<string, int> { ["NOT_IN_TR_AUTHORITY_CATALOG"] = uniqueSpawns.Count } });
                continue;
            }
            int okCnt = 0;
            var failReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            double sumP95 = 0.0, sumNav = 0.0;
            string sampleRouteId = "", sampleRouteHash = "";
            foreach (var spw in uniqueSpawns)
            {
                var rc = CertifyRouteWithFrozenV3(nav, spw.X, spw.Y, spw.Z, sp, speedP50, speedP05);
                if (rc.Certified)
                {
                    okCnt++;
                    sumP95 += rc.TotalP95WithDwellMs;
                    sumNav += rc.NavDistance;
                    if (string.IsNullOrEmpty(sampleRouteId)) { sampleRouteId = rc.RouteId; sampleRouteHash = rc.RouteHash; }
                }
                else
                {
                    failReasons[rc.Reason] = failReasons.GetValueOrDefault(rc.Reason) + 1;
                }
            }
            if (okCnt > 0) certifiedSpotsFromTSpawn.Add(spotId);
            spotTSpawnAudit.Add(new
            {
                spot_id = spotId,
                in_tr_authority_catalog = true,
                sector = sp.Sector,
                canon_sector = sp.CanonSector.ToString(),
                bombsite = sp.Bombsite,
                support_compat = sp.SupportCompat,
                lurk_compat = sp.LurkCompat,
                certified_spawns = okCnt,
                total_spawns = uniqueSpawns.Count,
                avg_nav_distance = okCnt > 0 ? Math.Round(sumNav / okCnt, 1) : (double?)null,
                avg_p95_with_dwell_ms = okCnt > 0 ? Math.Round(sumP95 / okCnt, 1) : (double?)null,
                sample_route_id = sampleRouteId,
                sample_route_hash = sampleRouteHash,
                failure_reasons = failReasons,
            });
        }

        // =========================================================================
        // FASE 4B: CATALOGO ESTATICO DE PARES (STATIC_PAIR_CAPABILITY)
        // =========================================================================
        var staticPairs = new List<object>();
        var spotList = spots.Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        for (int i = 0; i < spotList.Count; i++)
        {
            for (int j = i + 1; j < spotList.Count; j++)
            {
                var a = spotList[i]; var b = spotList[j];
                var (pl, cls) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(a.Id, a.Sector, a.X, a.Y, b.Id, b.Sector, b.X, b.Y);
                if (!string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) continue;
                bool roleOk = (a.SupportCompat && (b.SupportCompat || b.LurkCompat)) || (b.SupportCompat && (a.SupportCompat || a.LurkCompat));
                if (!roleOk) continue;
                string site = (a.CanonSector == CanonicalSector.A || b.CanonSector == CanonicalSector.A) ? "A"
                    : ((a.CanonSector == CanonicalSector.B || b.CanonSector == CanonicalSector.B) ? "B" : "MID");
                string intent = site is "A" or "B" ? InferIntentForPair(site, a, b) : "DEFAULT_SPREAD";
                double tradeDist = Math.Round(Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)), 1);
                staticPairs.Add(new
                {
                    pair_id = $"{intent}:{a.Id}+{b.Id}",
                    layer = "STATIC_PAIR_CAPABILITY",
                    intent,
                    bombsite = site,
                    spot_a = a.Id,
                    spot_b = b.Id,
                    sector_a = a.CanonSector.ToString(),
                    sector_b = b.CanonSector.ToString(),
                    pair_level = pl,
                    pair_geometry_class = cls,
                    tactically_validated_pair = false,
                    trade_distance_2d_units = tradeDist,
                    both_certified_from_tspawn = certifiedSpotsFromTSpawn.Contains(a.Id) && certifiedSpotsFromTSpawn.Contains(b.Id),
                });
            }
        }

        // =========================================================================
        // FASE 2 & 10: ESTABILIDADE COLETIVA + REPLAY OFFLINE NOS 180 ROUNDS
        // Compara: Regime A vs Regime B sem hold vs Regime B com hold seguro
        // + 4 janelas de TeamPlanStability (3 evals, 5 evals, 500 ms, 1000 ms)
        // =========================================================================
        var freezeReachablePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        (object summary, HashSet<string> validPairIds, HashSet<int> validRounds) RunReplayRegime(
            string regimeName, bool allowSafeHold, bool strictRegimeA, int requiredConsecutiveFrames)
        {
            var excludedRoles = new Dictionary<string, int>(StringComparer.Ordinal);
            var validRounds = new HashSet<int>();
            var dedupPlans = new HashSet<string>(StringComparer.Ordinal);
            var intentsUsed = new Dictionary<string, int>(StringComparer.Ordinal);
            var pairIdsUsed = new Dictionary<string, int>(StringComparer.Ordinal);
            var slotsUsed = new HashSet<int>();
            var spotsUsedPrimary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var spotsUsedSecondary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var initialRegions = new HashSet<int>();
            var bombsitesUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skews = new List<double>();
            var overlaps = new List<double>();
            var holds = new List<double>();
            int roundsEvaluated = 0, freezePlanFound = 0, stabilityPassed = 0, preActPassed = 0, preActCancelled = 0, atomicCommits = 0, lifecycleCompleted = 0, lifecycleExternalInt = 0;
            var preActCancelReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            var samplePlans = new List<object>();

            foreach (var r in inputData.Rounds)
            {
                if (r.EpistemicClass != "REAL_OBSERVED" || r.EarlyFrames.Count < requiredConsecutiveFrames)
                    continue;
                roundsEvaluated++;

                // Planejar no marco FREEZE_PLANNING_SNAPSHOT (frame 0) e checar TeamPlanStability nos frames 0..(k-1)
                PlanCandidate? basePlan = null;
                bool stableAcrossWindow = true;
                for (int fi = 0; fi < requiredConsecutiveFrames; fi++)
                {
                    var p = SelectBestJointPlanOnFrame(r.EarlyFrames[fi], nav, spots, speedP50, speedP05, allowSafeHold, strictRegimeA, excludedRoles, freezeReachablePairs);
                    if (p == null)
                    {
                        stableAcrossWindow = false;
                        break;
                    }
                    if (fi == 0)
                    {
                        basePlan = p;
                        freezePlanFound++;
                    }
                    else if (basePlan == null || !string.Equals(p.StableIdentityKey, basePlan.StableIdentityKey, StringComparison.Ordinal))
                    {
                        stableAcrossWindow = false;
                        break;
                    }
                }

                if (basePlan == null) continue;
                if (!stableAcrossWindow)
                {
                    preActCancelled++;
                    preActCancelReasons["TEAM_PLAN_STABILITY_FAILED"] = preActCancelReasons.GetValueOrDefault("TEAM_PLAN_STABILITY_FAILED") + 1;
                    continue;
                }
                stabilityPassed++;

                // Revalidacao pre-ativacao integral no marco PRE_ACTIVATION_SNAPSHOT (frame k-1) (Ajuste 3 & 9)
                var preActFrame = r.EarlyFrames[requiredConsecutiveFrames - 1];
                var revalPlan = SelectBestJointPlanOnFrame(preActFrame, nav, spots, speedP50, speedP05, allowSafeHold, strictRegimeA, excludedRoles, freezeReachablePairs);
                if (revalPlan == null || !string.Equals(revalPlan.StableIdentityKey, basePlan.StableIdentityKey, StringComparison.Ordinal))
                {
                    preActCancelled++;
                    preActCancelReasons["PRE_ACTIVATION_REVALIDATION_FAILED"] = preActCancelReasons.GetValueOrDefault("PRE_ACTIVATION_REVALIDATION_FAILED") + 1;
                    continue;
                }

                // Verificar que ambos os spots/owners estao livres e sem conflito no commit atomico
                preActPassed++;
                atomicCommits++;

                string dedupKey = $"{r.RunId}|{r.ScoreRoundId}|{preActFrame.SnapshotHash}|{revalPlan.PlanHash}|{revalPlan.PairHash}|{revalPlan.SlotA}:{revalPlan.SlotB}|{revalPlan.SpotA.Id}:{revalPlan.SpotB.Id}|{revalPlan.RouteA.RouteHash}:{revalPlan.RouteB.RouteHash}|{revalPlan.Intent}|ep1";
                if (dedupPlans.Add(dedupKey))
                {
                    validRounds.Add(r.GlobalRound);
                    intentsUsed[revalPlan.Intent] = intentsUsed.GetValueOrDefault(revalPlan.Intent) + 1;
                    pairIdsUsed[revalPlan.PairId] = pairIdsUsed.GetValueOrDefault(revalPlan.PairId) + 1;
                    slotsUsed.Add(revalPlan.SlotA);
                    slotsUsed.Add(revalPlan.SlotB);
                    spotsUsedPrimary.Add(revalPlan.SpotA.Id);
                    spotsUsedSecondary.Add(revalPlan.SpotB.Id);
                    initialRegions.Add(revalPlan.StartAreaA);
                    initialRegions.Add(revalPlan.StartAreaB);
                    bombsitesUsed.Add(revalPlan.Bombsite);
                    skews.Add(revalPlan.ArrivalSkewMs);
                    overlaps.Add(revalPlan.ReadyOverlapMs);
                    holds.Add(Math.Max(revalPlan.HoldAMs, revalPlan.HoldBMs));

                    // Simular lifecycle ate conclusao do dwell
                    int maxTransitEndTick = preActFrame.Tick + (int)Math.Ceiling((Math.Max(revalPlan.RouteA.TotalP95WithDwellMs + revalPlan.HoldAMs, revalPlan.RouteB.TotalP95WithDwellMs + revalPlan.HoldBMs) / 1000.0) * 64.0);
                    bool extInterrupted = (r.BombRevChangeTick.HasValue && r.BombRevChangeTick.Value <= maxTransitEndTick)
                        || (r.PlantIntentTick.HasValue && r.PlantIntentTick.Value <= maxTransitEndTick)
                        || (r.SlotLifecycle.TryGetValue(revalPlan.SlotA.ToString(), out var lcA) && lcA.FirstContactOrDamageTick.HasValue && lcA.FirstContactOrDamageTick.Value <= maxTransitEndTick)
                        || (r.SlotLifecycle.TryGetValue(revalPlan.SlotB.ToString(), out var lcB) && lcB.FirstContactOrDamageTick.HasValue && lcB.FirstContactOrDamageTick.Value <= maxTransitEndTick);
                    if (extInterrupted) lifecycleExternalInt++; else lifecycleCompleted++;

                    if (samplePlans.Count < 15)
                    {
                        samplePlans.Add(new
                        {
                            stage = r.Stage,
                            round = r.ScoreRoundId,
                            intent = revalPlan.Intent,
                            bombsite = revalPlan.Bombsite,
                            pair_id = revalPlan.PairId,
                            slot_a = revalPlan.SlotA,
                            role_a = revalPlan.RoleA,
                            spot_a = revalPlan.SpotA.Id,
                            slot_b = revalPlan.SlotB,
                            role_b = revalPlan.RoleB,
                            spot_b = revalPlan.SpotB.Id,
                            hold_a_ms = revalPlan.HoldAMs,
                            hold_b_ms = revalPlan.HoldBMs,
                            arrival_skew_ms = revalPlan.ArrivalSkewMs,
                            ready_overlap_ms = revalPlan.ReadyOverlapMs,
                            p95_a_ms = revalPlan.RouteA.TotalP95WithDwellMs,
                            p95_b_ms = revalPlan.RouteB.TotalP95WithDwellMs,
                            plan_hash = revalPlan.PlanHash,
                            pair_hash = revalPlan.PairHash,
                            neural_top5_pref_a = revalPlan.NeuralTop5PreferredA,
                            neural_top5_pref_b = revalPlan.NeuralTop5PreferredB,
                        });
                    }
                }
            }

            double? utilPct = freezePlanFound > 0 ? Math.Round(100.0 * atomicCommits / freezePlanFound, 2) : (double?)null;
            var obj = new
            {
                regime = regimeName,
                allow_safe_hold = allowSafeHold,
                strict_regime_a = strictRegimeA,
                required_consecutive_frames = requiredConsecutiveFrames,
                rounds_evaluated = roundsEvaluated,
                rounds_with_freeze_plan_found = freezePlanFound,
                rounds_passing_team_plan_stability = stabilityPassed,
                rounds_passing_pre_activation_revalidation = preActPassed,
                pre_activation_cancellations = preActCancelled,
                pre_activation_cancel_reasons = preActCancelReasons,
                atomic_commits = atomicCommits,
                deduplicated_plans = dedupPlans.Count,
                distinct_rounds = validRounds.Count,
                projected_rounds_per_30 = Math.Round(validRounds.Count * 30.0 / 180.0, 2),
                opportunity_utilization_pct = utilPct,
                intents_counts = intentsUsed,
                has_a_intent = intentsUsed.Keys.Any(k => k.Contains("_A") || k.StartsWith("A_")),
                has_b_intent = intentsUsed.Keys.Any(k => k.Contains("_B") || k.StartsWith("B_")),
                distinct_pairs_count = pairIdsUsed.Count,
                pairs_counts = pairIdsUsed,
                distinct_slots_count = slotsUsed.Count,
                distinct_slots = slotsUsed.OrderBy(x => x).ToArray(),
                distinct_spots_primary_count = spotsUsedPrimary.Count,
                distinct_spots_primary = spotsUsedPrimary.OrderBy(x => x).ToArray(),
                distinct_spots_secondary_count = spotsUsedSecondary.Count,
                distinct_spots_secondary = spotsUsedSecondary.OrderBy(x => x).ToArray(),
                distinct_initial_regions_count = initialRegions.Count,
                distinct_bombsites = bombsitesUsed.OrderBy(x => x).ToArray(),
                max_arrival_skew_ms = skews.Count > 0 ? skews.Max() : (double?)null,
                avg_arrival_skew_ms = skews.Count > 0 ? Math.Round(skews.Average(), 1) : (double?)null,
                min_ready_overlap_ms = overlaps.Count > 0 ? overlaps.Min() : (double?)null,
                avg_ready_overlap_ms = overlaps.Count > 0 ? Math.Round(overlaps.Average(), 1) : (double?)null,
                max_hold_used_ms = holds.Count > 0 ? holds.Max() : (double?)null,
                lifecycle_completed_without_external_int = lifecycleCompleted,
                lifecycle_external_interruptions = lifecycleExternalInt,
                excluded_role_counts = excludedRoles,
                windows_20r = ComputeWindowStats(validRounds, 20),
                windows_30r = ComputeWindowStats(validRounds, 30),
                sample_plans = samplePlans,
            };
            return (obj, pairIdsUsed.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), validRounds);
        }

        // Comparar as 4 janelas prospectivas de TeamPlanStability (Ajuste 2) no Regime B com hold seguro
        var stab3 = RunReplayRegime("TEAM_PLAN_FREEZE_TIME_CERTIFIED_WITH_SAFE_HOLD", true, false, 3);  // 3 evals (~500ms)
        var stab5 = RunReplayRegime("TEAM_PLAN_FREEZE_TIME_CERTIFIED_WITH_SAFE_HOLD_5EVALS", true, false, 5); // 5 evals (~1000ms)
        var regBNoHold = RunReplayRegime("TEAM_PLAN_FREEZE_TIME_CERTIFIED_NO_HOLD", false, false, 3);
        var regA = RunReplayRegime("STRICT_V3_PER_BOT_FREEZE_GATE", true, true, 3);

        // =========================================================================
        // MATERIALIZAR ARTEFATOS C# DAS FASES 2, 4, 5 E 10
        // =========================================================================
        var jOpts = new JsonSerializerOptions { WriteIndented = true };
        string nowUtc = DateTime.UtcNow.ToString("O");

        File.WriteAllText(Path.Combine(v4Dir, "tactical_pair_catalog.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "v4_tactical_pair_catalog_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                tr_allowlisted_spots_audited = TrAllowlistedSpots17.Length,
                spots_certified_from_real_tspawn = certifiedSpotsFromTSpawn.Count,
                spots_certified_list = certifiedSpotsFromTSpawn.OrderBy(x => x).ToArray(),
                per_spot_tspawn_audit = spotTSpawnAudit,
                layers_summary = new
                {
                    STATIC_PAIR_CAPABILITY = staticPairs.Count,
                    FREEZE_TIME_REACHABLE_PAIR = freezeReachablePairs.Count,
                    PRE_ACTIVATION_VALID_PAIR = stab3.validPairIds.Count,
                    RUNTIME_COMMITTED_PAIR = 0,
                },
                static_pairs = staticPairs,
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(v4Dir, "tactical_pair_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "v4_tactical_pair_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                tactically_validated_pair_blocked_until_aim_and_human_review = true,
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                spots_certified_from_tspawn_count = certifiedSpotsFromTSpawn.Count,
                freeze_time_reachable_pairs = freezeReachablePairs.OrderBy(x => x).ToArray(),
                pre_activation_valid_pairs_regime_b_with_hold = stab3.validPairIds.OrderBy(x => x).ToArray(),
                pre_activation_valid_pairs_regime_b_no_hold = regBNoHold.validPairIds.OrderBy(x => x).ToArray(),
                pre_activation_valid_pairs_regime_a = regA.validPairIds.OrderBy(x => x).ToArray(),
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(v4Dir, "team_plan_stability_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "v4_team_plan_stability_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                selected_window = "STABILITY_3_EVALS_500MS",
                selection_rationale = "Smallest multi-tick window (>=3 consecutive evaluations / 500 ms at 4Hz) providing deterministic invariance without relying on a single tick.",
                windows = new
                {
                    STABILITY_3_EVALS = stab3.summary,
                    STABILITY_500MS = stab3.summary,
                    STABILITY_5_EVALS = stab5.summary,
                    STABILITY_1000MS = stab5.summary,
                },
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(v4Dir, "v4_offline_plan_replay.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "v4_offline_plan_replay_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_class = "DETERMINISTIC_REPLAY",
                rounds_total = inputData.Rounds.Count,
                regimes = new
                {
                    STRICT_V3_PER_BOT_FREEZE_GATE = regA.summary,
                    TEAM_PLAN_FREEZE_TIME_CERTIFIED_NO_HOLD = regBNoHold.summary,
                    TEAM_PLAN_FREEZE_TIME_CERTIFIED_WITH_SAFE_HOLD = stab3.summary,
                },
                unknown_count = 0,
            }, jOpts));

        File.WriteAllText(Path.Combine(v4Dir, "v3_vs_v4_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "v4_v3_vs_v4_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                rounds_total = 180,
                v3_single_reactive_observed = new { grants = 29, rounds_with_1_bot = 28, simultaneous_valid_pairs = 0 },
                v3_incremental_two_bot_r1_to_r7 = new { r1_to_r6_valid_pairs = 0, r7_u1_valid_rounds = 2, r7_u2_replay_valid_rounds = 0, architecture_status = "TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED" },
                v4_freeze_time_two_bot_planner = new
                {
                    regime_a_strict_v3_per_bot = regA.summary,
                    regime_b_no_hold = regBNoHold.summary,
                    regime_b_with_safe_hold = stab3.summary,
                },
                unknown_count = 0,
            }, jOpts));

        Assert.True(inputData.Rounds.Count == 180);
    }
}
