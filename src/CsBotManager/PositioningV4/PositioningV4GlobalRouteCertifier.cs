using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CsBotManager.PositioningV4;

public sealed record PositioningV4Waypoint(float X, float Y, float Z, int AreaId, string PhaseTag, string? ChokeFrontierId = null);

public sealed record PositioningV4PhaseRoute(
    string PhaseName,
    string PhaseRouteId,
    string PhaseRouteHash,
    int[] NavAreas,
    PositioningV4Waypoint[] Waypoints,
    double NavLengthUnits,
    double DurationP50Ms,
    double DurationP95Ms,
    double DeadlineMs);

public sealed record PositioningV4GlobalRoute(
    bool Certified,
    string RejectReason,
    string GlobalExecutionRouteId,
    string GlobalRouteHash,
    string CertificationDigest,
    string SpotId,
    CanonicalSector CanonSector,
    string StagingRegionId,
    bool UsesBAppsChoke,
    string[] ChokeFrontiersCrossed,
    double TotalNavLengthUnits,
    double DetourRatio,
    PositioningV4PhaseRoute? OpeningRoute,
    PositioningV4PhaseRoute? StagingRoute,
    PositioningV4PhaseRoute? FinalV3Route,
    double ArrivalAtStagingP50Ms,
    double TotalP95Ms,
    double KnifeSafeWindowMs);

/// <summary>
/// Certificador de rotas globais V4 em 3 fases (OPENING_TRANSIT_ROUTE -> STAGING_APPROACH_ROUTE -> FINAL_APPROACH_V3_ROUTE).
/// Preserva integralmente MinPortalWidthUnits=24.0u, zero STEP_UP, 550u/650u e 18.0s P95 na FINAL_APPROACH_V3_ROUTE.
/// Consulta PositioningV4PhysicallyCertifiedPortalOverride exclusivamente no escopo fechado B Apps FORWARD.
/// </summary>
public sealed class PositioningV4GlobalRouteCertifier
{
    public const double EmpiricalSpeedP50Ups = 281.5;   // empirical_budget_model.json (R5) p50_median
    public const double EmpiricalSpeedP05Ups = 220.93;  // empirical_budget_model.json (R5) p05_conservative_for_p95_duration
    public const double MaxDetourRatio = 1.35;
    public const double WeaponSwitchLeadTimeMs = 1200.0;
    public const double KnifeSpeedMultiplier = 250.0 / 220.0;

    private readonly PositioningV4PhysicallyCertifiedPortalOverride _portalOverride;
    private readonly string _navMeshSha256;
    private readonly string _probeDigest;

    public PositioningV4GlobalRouteCertifier(
        PositioningV4PhysicallyCertifiedPortalOverride portalOverride,
        string? navMeshSha256 = null,
        string? probeDigest = null)
    {
        _portalOverride = portalOverride;
        _navMeshSha256 = string.IsNullOrWhiteSpace(navMeshSha256)
            ? PositioningV4PhysicallyCertifiedPortalOverride.FrozenDeMirageNavMeshSha256
            : navMeshSha256;
        _probeDigest = string.IsNullOrWhiteSpace(probeDigest)
            ? PositioningV4PhysicallyCertifiedPortalOverride.PhaseDGeometryProbeDigest
            : probeDigest;
    }

    public PositioningV4GlobalRoute BuildAndCertify(
        NavMeshGraph nav,
        float startX, float startY, float startZ,
        string spotId, CanonicalSector canonSector,
        float targetX, float targetY, float targetZ,
        string intent,
        bool v4FlagsEnabled,
        int botSlot)
    {
        if (nav == null || !v4FlagsEnabled)
            return Fail(spotId, canonSector, "V4_DISABLED_OR_NO_NAVMESH");

        var pStart = nav.ProjectPoint(startX, startY, startZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint(targetX, targetY, targetZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (!pStart.IsValid || !pEnd.IsValid)
            return Fail(spotId, canonSector, "NAVMESH_PROJECTION_FAILED");

        bool isBAppsSpot = spotId.Contains("apps", StringComparison.OrdinalIgnoreCase)
                        || spotId.Contains("tapete", StringComparison.OrdinalIgnoreCase);

        var banned = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        var bannedUntraversableOrSpecial = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        int[] areas = Array.Empty<int>();
        var frontiersCrossed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int attempt = 0; attempt < 64; attempt++)
        {
            var r = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, pStart.AreaId, pEnd.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, banned, preferWidePortals: false);
            if (!r.Connected || r.Areas.Length < 2)
                return Fail(spotId, canonSector, "NO_CERTIFIED_PATH");

            bool allOk = true;
            frontiersCrossed.Clear();
            for (int i = 1; i < r.Areas.Length; i++)
            {
                int a = r.Areas[i - 1], b = r.Areas[i];
                var edge = nav.EvaluateDirectedEdgeTraversability(a, b, allowExplicitSpecialTransition: false);
                if (!edge.Traversable || edge.Status == DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition)
                {
                    banned.Add((a, b)); bannedUntraversableOrSpecial.Add((a, b)); allOk = false; break;
                }
                double pw = nav.GetPortalWidth(a, b);
                if (pw >= 0.0 && pw < PositioningV3SegmentCertifier.MinPortalWidthUnits)
                {
                    if (isBAppsSpot)
                    {
                        var ov = _portalOverride.Evaluate(new PortalOverrideQuery(
                            "de_mirage", "TR", "POSITIONING_V4", "B_APPS", a, b,
                            intent, spotId, _navMeshSha256, _probeDigest, v4FlagsEnabled,
                            PrimaryWeaponReady: true, BotSlot: botSlot));
                        if (ov.Allowed)
                        {
                            frontiersCrossed.Add(ov.FrontierId);
                            continue;
                        }
                    }
                    banned.Add((a, b)); allOk = false; break;
                }
            }
            if (allOk) { areas = r.Areas; break; }
        }
        if (areas.Length < 2) return Fail(spotId, canonSector, "NO_CERTIFIED_WIDE_OR_E2_PATH");

        // Coerencia de setor (nunca atravessar CT spawn ou bombsite oposto)
        foreach (int a in areas)
        {
            if (!nav.TryGetAreaView(a, out var av)) continue;
            if (av.Cx < -1450f && av.Cy < -1750f) return Fail(spotId, canonSector, "CROSSES_CT_SPAWN");
            if (canonSector == CanonicalSector.A && av.Cx < -700f && av.Cy > 350f) return Fail(spotId, canonSector, "CROSSES_B");
            if (canonSector == CanonicalSector.B && av.Cy < -1150f) return Fail(spotId, canonSector, "CROSSES_A");
            if (canonSector == CanonicalSector.Mid && (av.Cy < -1450f || (av.Cx < -1350f && av.Cy > 150f))) return Fail(spotId, canonSector, "CROSSES_SITE");
        }

        var cum = ComputePortalCumDist(nav, areas, startX, startY, startZ, targetX, targetY, targetZ);
        double totalDist = cum[^1];
        // Compara DetourRatio contra a menor rota fisicamente caminhavel (sem atalhos ExplicitSpecialTransition/invalidos)
        var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            nav, pStart.AreaId, pEnd.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, bannedUntraversableOrSpecial, preferWidePortals: false);
        double rawDist = rawRes.Connected && rawRes.Areas.Length > 0
            ? ComputePortalCumDist(nav, rawRes.Areas, startX, startY, startZ, targetX, targetY, targetZ)[^1]
            : totalDist;
        double ratio = rawDist > 1.0 ? Math.Round(totalDist / rawDist, 3) : 1.0;
        if (ratio > MaxDetourRatio)
            return Fail(spotId, canonSector, $"DETOUR_RATIO_EXCEEDED:{ratio:F2}x");

        int openIdx = 1;
        double targetOpen = Math.Min(1350.0, totalDist * 0.42);
        for (int i = 1; i < areas.Length - 2; i++) { if (cum[i] <= targetOpen) openIdx = i; else break; }

        var stgSpec = PositioningV4StagingRegionCatalog.ResolveRegionForSpot(spotId, canonSector);

        // 2B.12-R5: Priorizar sIdx mais recuado dentro da faixa segura V3 (rem in [480u, 640u] para A, [420u, 620u] demais),
        // garantindo handoff V4->V3 na entrada coberta da Staging Region antes da LOS de CTs (ex: Area 1336 A Ramp),
        // respeitando estritamente os limites congelados V3 (550u/650u e 18.0s). Zero desconto de faca!
        double prefMin = canonSector == CanonicalSector.A ? 480.0 : 420.0;
        double prefMax = canonSector == CanonicalSector.A ? 640.0 : 620.0;
        var candidateSplitIndices = new List<int>();
        for (int sIdx = Math.Max(openIdx + 1, 1); sIdx <= areas.Length - 2; sIdx++)
        {
            double rem = totalDist - cum[sIdx];
            if (rem >= prefMin && rem <= prefMax) candidateSplitIndices.Add(sIdx);
        }
        for (int sIdx = areas.Length - 2; sIdx >= Math.Max(openIdx + 1, 1); sIdx--)
        {
            double rem = totalDist - cum[sIdx];
            if (rem >= 280.0 && rem <= 1250.0 && !candidateSplitIndices.Contains(sIdx))
                candidateSplitIndices.Add(sIdx);
        }

        foreach (int sIdx in candidateSplitIndices)
        {
            if (!nav.TryGetAreaView(areas[openIdx], out var oAv) || !nav.TryGetAreaView(areas[sIdx], out var sAv)) continue;

            var cOpen = BuildPhaseRoute(nav, "OPENING_TRANSIT_ROUTE", areas[0..(openIdx + 1)], startX, startY, startZ, oAv.Cx, oAv.Cy, oAv.Cz, PositioningV4TeamExecutionLifecycle.OpeningPhaseDeadlineMs, false);
            if (cOpen == null) continue;
            var cStg = BuildPhaseRoute(nav, "STAGING_APPROACH_ROUTE", areas[openIdx..(sIdx + 1)], oAv.Cx, oAv.Cy, oAv.Cz, sAv.Cx, sAv.Cy, sAv.Cz, PositioningV4TeamExecutionLifecycle.StagingApproachDeadlineMs, false);
            if (cStg == null) continue;
            var cFin = BuildPhaseRoute(nav, "FINAL_APPROACH_V3_ROUTE", areas[sIdx..areas.Length], sAv.Cx, sAv.Cy, sAv.Cz, targetX, targetY, targetZ, PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs, true);
            if (cFin == null) continue;

            // PRIMARY_FROM_FREEZE_END: nenhum deadline ou P95 assume ganho de velocidade da faca (knifeSaved = 0.0)
            double knifeSafeWin = 0.0;
            double knifeSaved = 0.0;
            double totP95 = Math.Round(cOpen.DurationP95Ms + cStg.DurationP95Ms + cFin.DurationP95Ms - knifeSaved, 1);
            if (totP95 > PositioningV4TeamExecutionLifecycle.GlobalTacticalDeadlineMs) continue;

            string gid = $"v4_full_{spotId}_a{pStart.AreaId}_stg{sAv.AreaId}";
            string ghash = Sha256Hex($"{gid}|{cOpen.PhaseRouteHash}|{cStg.PhaseRouteHash}|{cFin.PhaseRouteHash}");
            string cdig = Sha256Hex($"2B12_R1_V4_CERT|{ghash}|{totP95}|{cFin.DurationP95Ms}|{_navMeshSha256}");

            return new PositioningV4GlobalRoute(
                Certified: true,
                RejectReason: string.Empty,
                GlobalExecutionRouteId: gid,
                GlobalRouteHash: ghash,
                CertificationDigest: cdig,
                SpotId: spotId,
                CanonSector: canonSector,
                StagingRegionId: stgSpec.RegionId,
                UsesBAppsChoke: frontiersCrossed.Count > 0,
                ChokeFrontiersCrossed: frontiersCrossed.OrderBy(x => x).ToArray(),
                TotalNavLengthUnits: Math.Round(totalDist, 1),
                DetourRatio: ratio,
                OpeningRoute: cOpen,
                StagingRoute: cStg,
                FinalV3Route: cFin,
                ArrivalAtStagingP50Ms: Math.Round(cOpen.DurationP50Ms + cStg.DurationP50Ms - knifeSaved, 1),
                TotalP95Ms: totP95,
                KnifeSafeWindowMs: Math.Round(knifeSafeWin, 1));
        }
        return Fail(spotId, canonSector, "NO_VALID_3PHASE_BUDGET");
    }

    private PositioningV4PhaseRoute? BuildPhaseRoute(
        NavMeshGraph nav, string phaseName, int[] sub,
        float sx, float sy, float sz, float ex, float ey, float ez,
        double deadlineMs, bool isV3Final)
    {
        var wps = new List<PositioningV4Waypoint>();
        int segStart = 0, segCount = 0;
        double totalLen = 0.0;
        float cx = sx, cy = sy, cz = sz;

        while (segStart < sub.Length)
        {
            int bestEnd = segStart;
            double bestNav = 0.0, acc = 0.0;
            float bx = cx, by = cy, bz = cz, px = cx, py = cy, pz = cz;
            string? chokeInSeg = null;

            for (int j = segStart; j < sub.Length; j++)
            {
                if (j > segStart && _portalOverride.IsCertifiedForwardEdge(sub[j - 1], sub[j], out string fid))
                    chokeInSeg = fid;

                float nx, ny, nz;
                if (j == 0) { nx = sx; ny = sy; nz = sz; }
                else if (j == sub.Length - 1) { nx = ex; ny = ey; nz = ez; }
                else if (nav.TryGetPortalMidpoint(sub[j - 1], sub[j], out float mx, out float my, out float mz)) { nx = mx; ny = my; nz = mz; }
                else if (nav.TryGetAreaView(sub[j], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
                else break;

                double step = Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py) + (nz - pz) * (nz - pz));
                double cNav = acc + step;
                double cPhys = Math.Sqrt((nx - cx) * (nx - cx) + (ny - cy) * (ny - cy) + (nz - cz) * (nz - cz));
                if (cPhys <= 550.0 && cNav <= 650.0)
                {
                    acc = cNav; px = nx; py = ny; pz = nz; bestEnd = j; bestNav = cNav; bx = nx; by = ny; bz = nz;
                }
                else break;
            }
            if (bestEnd == segStart && segStart < sub.Length - 1) return null;
            wps.Add(new PositioningV4Waypoint(bx, by, bz, sub[bestEnd], phaseName, chokeInSeg));
            segCount++;
            totalLen += bestNav;
            if (bestEnd >= sub.Length - 1) break;
            segStart = bestEnd; cx = bx; cy = by; cz = bz;
            if (segCount > 12) return null;
        }

        int handoffs = Math.Max(0, segCount - 1);
        double overheads = (isV3Final ? 250.0 : 150.0) + segCount * 250.0 + handoffs * 150.0 + (isV3Final ? 1200.0 : 800.0);
        double p50 = Math.Round((totalLen / EmpiricalSpeedP50Ups) * 1000.0 + overheads, 1);
        double p95 = Math.Round((totalLen / EmpiricalSpeedP05Ups) * 1000.0 + overheads + (isV3Final ? (PositioningV4TeamExecutionLifecycle.ReadyDwellMs + 250.0) : 150.0), 1);
        if (p95 > deadlineMs) return null;

        string prid = $"{phaseName.ToLowerInvariant()}_a{sub[0]}_to_a{sub[^1]}_s{segCount}";
        string prhash = Sha256Hex($"{prid}|{string.Join(",", sub)}");
        return new PositioningV4PhaseRoute(phaseName, prid, prhash, sub, wps.ToArray(), Math.Round(totalLen, 1), p50, p95, deadlineMs);
    }

    private static double[] ComputePortalCumDist(NavMeshGraph nav, int[] areas, float sx, float sy, float sz, float ex, float ey, float ez)
    {
        var cum = new double[areas.Length];
        float px = sx, py = sy, pz = sz;
        double acc = 0.0;
        for (int i = 0; i < areas.Length; i++)
        {
            float nx, ny, nz;
            if (i == 0) { nx = sx; ny = sy; nz = sz; }
            else if (i == areas.Length - 1) { nx = ex; ny = ey; nz = ez; }
            else if (nav.TryGetPortalMidpoint(areas[i - 1], areas[i], out float mx, out float my, out float mz)) { nx = mx; ny = my; nz = mz; }
            else if (nav.TryGetAreaView(areas[i], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
            else { nx = px; ny = py; nz = pz; }
            acc += Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py) + (nz - pz) * (nz - pz));
            cum[i] = acc; px = nx; py = ny; pz = nz;
        }
        return cum;
    }

    private static PositioningV4GlobalRoute Fail(string spotId, CanonicalSector sec, string reason) =>
        new(false, reason, "", "", "", spotId, sec, "", false, Array.Empty<string>(), 0, 0, null, null, null, 0, 0, 0);

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
