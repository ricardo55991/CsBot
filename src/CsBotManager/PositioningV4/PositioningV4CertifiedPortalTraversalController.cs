using System;
using System.Security.Cryptography;
using System.Text;

namespace CsBotManager.PositioningV4;

public enum PositioningV4PortalTraversalState
{
    PORTAL_APPROACH = 0,
    PORTAL_ALIGNMENT = 1,
    PORTAL_ENTRY = 2,
    PORTAL_CROSSING = 3,
    PORTAL_EXIT_CONFIRMED = 4,
    PORTAL_TRAVERSAL_FAILED = 5,
}

public readonly record struct PostRecoveryPortalMemory(
    string PortalDigest,
    int SourceAreaId,
    int DestinationAreaId,
    float BlockedAnchorX,
    float BlockedAnchorY,
    double FailedDirX,
    double FailedDirY,
    float EscapeEndX,
    float EscapeEndY,
    int ExpiresAtTick)
{
    public bool IsActiveFor(string portalDigest, int tick) =>
        !string.IsNullOrEmpty(PortalDigest)
        && string.Equals(PortalDigest, portalDigest, StringComparison.Ordinal)
        && tick <= ExpiresAtTick;
}

/// <summary>
/// MOV-01 (P1): Memoria espacial curta de obstaculo adjacente independente do portalDigest anterior,
/// permitindo que o steering proativo evite a face lateral do mesmo obstaculo apos cruzar o primeiro portal.
/// </summary>
public readonly record struct RecentObstacleMemory(
    float AnchorX,
    float AnchorY,
    int ExpiresAtTick)
{
    public bool IsActive(int tick, float botX, float botY, double maxActiveDistU = 96.0)
    {
        if (tick > ExpiresAtTick) return false;
        double dx = botX - AnchorX, dy = botY - AnchorY;
        return (dx * dx + dy * dy) <= (maxActiveDistU * maxActiveDistU);
    }
}

public sealed record PortalTraversalStepResult(
    PositioningV4PortalTraversalState State,
    int PreviousAreaIndex,
    int NextAreaIndex,
    bool PortalAdvanced,
    string AdvancementReason,
    float TargetX,
    float TargetY,
    float TargetZ,
    double PortalPlaneSignedDistU,
    double LateralPortalCoordU,
    int SourceAreaId,
    int DestinationAreaId,
    string PortalDigest,
    bool UseCertifiedLocalPortalTargetOnly,
    bool CertifiedPortalConditionsValid,
    bool PermissibleStepAhead,
    bool OffRouteOvershootRejoin = false);

/// <summary>
/// Fase D (2B.12-R3): Controlador de travessia certificada de portal.
/// Resolve avanco prematuro por raio cego (56u) em portais curtos consecutivos (ex: 611->693->704->740),
/// impede corte de quina (LOOKAHEAD_CUTS_CORNER) e vincula toda travessia a map/NavMesh/route/portal digest.
/// </summary>
public sealed class PositioningV4CertifiedPortalTraversalController
{
    public const double PortalPlaneCrossingMinU = 8.0;
    public const double AllowedVerticalDeltaU = 72.0;
    public const double CorridorContainMarginU = 180.0;

    private readonly string _mapId;
    private readonly string _navMeshSha256;

    public PositioningV4CertifiedPortalTraversalController(
        string mapId = "de_mirage",
        string? navMeshSha256 = null)
    {
        _mapId = mapId;
        _navMeshSha256 = string.IsNullOrWhiteSpace(navMeshSha256)
            ? PositioningV4PhysicallyCertifiedPortalOverride.FrozenDeMirageNavMeshSha256
            : navMeshSha256;
    }

    public PortalTraversalStepResult EvaluateTraversal(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        float botX, float botY, float botZ,
        int currentNavAreaId,
        PostRecoveryPortalMemory? postRecoveryMemory = null,
        int currentTick = 0,
        Func<float, float, float, float, float, float, bool?>? tryTraceWall = null,
        Func<float, float, float, float, float, float, bool?>? tryTraceNavHull = null,
        RecentObstacleMemory? recentObstacleMemory = null,
        float botVelZ = 0f)
    {
        var areas = phaseRoute.NavAreas;
        if (areas == null || areas.Length == 0)
        {
            return new(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED,
                0, 0, false, "EMPTY_NAV_AREAS", botX, botY, botZ, 0.0, 0.0, -1, -1, "", true, false, false);
        }

        int idx = Math.Clamp(currentAreaIndex, 0, areas.Length - 1);
        if (idx >= areas.Length - 1)
        {
            int endArea = areas[^1];
            float ex = botX, ey = botY, ez = botZ;
            if (phaseRoute.Waypoints.Length > 0)
            {
                var lw = phaseRoute.Waypoints[^1];
                ex = lw.X; ey = lw.Y; ez = lw.Z;
            }
            else if (nav.TryGetAreaView(endArea, out var avEnd))
            {
                ex = avEnd.Cx; ey = avEnd.Cy; ez = avEnd.Cz;
            }
            return new(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED,
                idx, idx, false, "AT_FINAL_AREA", ex, ey, ez, 0.0, 0.0, endArea, endArea,
                ComputePortalDigest(phaseRoute.PhaseRouteHash, endArea, endArea),
                UseCertifiedLocalPortalTargetOnly: true, CertifiedPortalConditionsValid: true, PermissibleStepAhead: false);
        }

        int srcArea = areas[idx];
        int dstArea = areas[idx + 1];
        string portalDigest = ComputePortalDigest(phaseRoute.PhaseRouteHash, srcArea, dstArea);

        bool hasSrc = nav.TryGetAreaView(srcArea, out var avSrc);
        bool hasDst = nav.TryGetAreaView(dstArea, out var avDst);
        bool hasPortal = nav.TryGetPortalMidpoint(srcArea, dstArea, out float pmx, out float pmy, out float pmz);
        bool hasBridge = false;
        float bridgeX = 0f, bridgeY = 0f, bridgeZ = 0f;
        if (!hasPortal)
        {
            hasBridge = nav.TryGetClosestBoundaryBridgePoint(srcArea, dstArea, out bridgeX, out bridgeY, out bridgeZ);
        }

        float tgtX = hasPortal ? pmx : (hasBridge ? bridgeX : (hasDst ? avDst.Cx : botX));
        float tgtY = hasPortal ? pmy : (hasBridge ? bridgeY : (hasDst ? avDst.Cy : botY));
        float tgtZ = hasPortal ? pmz : (hasBridge ? bridgeZ : (hasDst ? avDst.Cz : botZ));

        // Normal unitaria source -> destination (ou currentNavAreaId -> destination se redirecionado por MOV-01)
        int effSrcArea = srcArea;
        bool hasEffSrc = hasSrc;
        var avEffSrc = avSrc;

        // MOV-RC1: Se o bot recuou/deslizou para a area anterior (areas[idx - 1]),
        // redireciona o alvo local para reentrar pelo portal (areas[idx - 1] -> srcArea) antes de tentar srcArea -> dstArea.
        if (idx > 0 && currentNavAreaId == areas[idx - 1])
        {
            int prevArea = areas[idx - 1];
            if (nav.TryGetPortalMidpoint(prevArea, srcArea, out float rpx, out float rpy, out float rpz))
            {
                tgtX = rpx; tgtY = rpy; tgtZ = rpz;
                hasPortal = true;
                effSrcArea = prevArea;
                hasEffSrc = nav.TryGetAreaView(prevArea, out avEffSrc);
            }
            else if (nav.TryGetClosestBoundaryBridgePoint(prevArea, srcArea, out float rbx, out float rby, out float rbz))
            {
                tgtX = rbx; tgtY = rby; tgtZ = rbz;
                effSrcArea = prevArea;
                hasEffSrc = nav.TryGetAreaView(prevArea, out avEffSrc);
            }
            else if (hasSrc)
            {
                tgtX = avSrc.Cx; tgtY = avSrc.Cy; tgtZ = avSrc.Cz;
                effSrcArea = prevArea;
                hasEffSrc = nav.TryGetAreaView(prevArea, out avEffSrc);
            }
        }
        // MOV-01: Se o bot desceu/contornou uma aresta de drop-down (ex.: 982->945 via 946) e está em uma área
        // adjacente caminhável até dstArea (mais nivelada em Z que srcArea ou sem midpoint 2D de drop),
        // direciona o alvo local para a travessia (currentNavAreaId -> dstArea) em vez de puxá-lo de volta para o degrau.
        // Não altera currentAreaOnCertifiedRoute nem CertifiedPortalConditionsValid (preserva fail-safe off-corridor).
        else if (currentNavAreaId > 0 && currentNavAreaId != srcArea && currentNavAreaId != dstArea && hasDst)
        {
            bool dstMoreLevelOrNoDropMid = !hasPortal ||
                (hasSrc && Math.Abs(botZ - avDst.Cz) + 20.0 < Math.Abs(botZ - avSrc.Cz));
            var adjEdge = nav.EvaluateDirectedEdgeTraversability(currentNavAreaId, dstArea, allowExplicitSpecialTransition: false);
            if (dstMoreLevelOrNoDropMid
                && adjEdge.Traversable
                && adjEdge.Status != DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition)
            {
                double adjPw = nav.GetPortalWidth(currentNavAreaId, dstArea);
                if (adjPw < 0.0 || adjPw >= PositioningV3SegmentCertifier.MinPortalWidthUnits)
                {
                    effSrcArea = currentNavAreaId;
                    hasEffSrc = nav.TryGetAreaView(currentNavAreaId, out avEffSrc);
                    if (nav.TryGetPortalMidpoint(currentNavAreaId, dstArea, out float apx, out float apy, out float apz))
                    {
                        tgtX = apx; tgtY = apy; tgtZ = apz;
                    }
                    else if (nav.TryGetClosestBoundaryBridgePoint(currentNavAreaId, dstArea, out float abx, out float aby, out float abz))
                    {
                        tgtX = abx; tgtY = aby; tgtZ = abz;
                    }
                    else
                    {
                        tgtX = avDst.Cx; tgtY = avDst.Cy; tgtZ = avDst.Cz;
                    }
                }
            }
        }

        // Normal unitaria effSrc -> destination
        double nx = hasEffSrc && hasDst ? (avDst.Cx - avEffSrc.Cx) : (tgtX - botX);
        double ny = hasEffSrc && hasDst ? (avDst.Cy - avEffSrc.Cy) : (tgtY - botY);
        double nlen = Math.Sqrt(nx * nx + ny * ny);
        if (nlen > 1e-4) { nx /= nlen; ny /= nlen; } else { nx = 1.0; ny = 0.0; }

        // 2B.12-R4: Em areas triangulares/inclinadas (ex: 757->981), se o midpoint de AABB overlap
        // cair atras de avSrc.Centroid na direcao da rota, usar centroide de dstArea para evitar inversao 180!
        if (effSrcArea == srcArea && hasPortal && hasSrc && hasDst)
        {
            double fwdDot = (tgtX - avSrc.Cx) * nx + (tgtY - avSrc.Cy) * ny;
            if (fwdDot < -4.0)
            {
                tgtX = avDst.Cx; tgtY = avDst.Cy; tgtZ = avDst.Cz;
            }
        }

        // M1: Memoria pos-recovery associada ao portalDigest para selecionar ponto lateral alternativo
        // na mesma aresta compartilhada, evitando reentrada imediata no obstaculo que acabou de falhar.
        bool usedPostRecoveryAltTarget = false;
        if (effSrcArea == srcArea
            && hasPortal
            && postRecoveryMemory is { } mem
            && mem.IsActiveFor(portalDigest, currentTick)
            && nav.TryGetPortalSegment(srcArea, dstArea, out float sx0, out float sy0, out float sz0, out float sx1, out float sy1, out float sz1))
        {
            double segLen = Dist2D(sx0, sy0, sx1, sy1);
            if (segLen > 2.0 * PositioningV4CorridorSteeringController.HullHalfWidthUnits + 8.0)
            {
                double tMin = Math.Clamp(PositioningV4CorridorSteeringController.HullHalfWidthUnits / segLen, 0.08, 0.45);
                double tMax = 1.0 - tMin;
                Span<double> fracs = stackalloc double[4] { tMin, 0.25, 0.75, tMax };
                bool hasFailedDirMem = !double.IsNaN(mem.FailedDirX) && !double.IsNaN(mem.FailedDirY);

                for (int pass = 0; pass < 3 && !usedPostRecoveryAltTarget; pass++)
                {
                    bool enforceDirCheck = pass == 0 && hasFailedDirMem;
                    double minDistBlocked = pass == 2 ? 14.0 : 28.0;
                    bool requireSameEscapeSide = pass == 2;
                    double bestScore = double.MaxValue;
                    float bestCx = tgtX, bestCy = tgtY, bestCz = tgtZ;
                    bool foundAlt = false;
                    bool foundAltHull = false;

                    for (int fi = 0; fi < fracs.Length; fi++)
                    {
                        double t = Math.Clamp(fracs[fi], tMin, tMax);
                        float cx = (float)(sx0 + (sx1 - sx0) * t);
                        float cy = (float)(sy0 + (sy1 - sy0) * t);
                        float cz = (float)(sz0 + (sz1 - sz0) * t);

                        // Preservar invariante 2B.12-R4: nao escolher candidato atras de avSrc na direcao da rota.
                        if (hasSrc && hasDst && ((cx - avSrc.Cx) * nx + (cy - avSrc.Cy) * ny) < -4.0)
                            continue;

                        // Causa 1A (W44_PORTAL_743_783) + P1 R4: rejeita apenas trajeto que efetivamente atravessa
                        // sobre BlockedAnchor (min(10u, 0.65 * distBotBlk)), sem descartar o cone lateral em d=12..17.9u.
                        double toCandX = cx - botX, toCandY = cy - botY;
                        double toBlkX = mem.BlockedAnchorX - botX, toBlkY = mem.BlockedAnchorY - botY;
                        double distBotBlk = Dist2D(botX, botY, mem.BlockedAnchorX, mem.BlockedAnchorY);
                        double crossBlockThreshold = Math.Min(10.0, Math.Max(0.0, distBotBlk * 0.65));
                        if ((toCandX * toBlkX + toCandY * toBlkY) > 0.0
                            && PositioningV4CorridorSteeringController.PointToSegmentDistance2D(
                                mem.BlockedAnchorX, mem.BlockedAnchorY, botX, botY, cx, cy) < crossBlockThreshold)
                            continue;

                        double distBlocked = Dist2D(cx, cy, mem.BlockedAnchorX, mem.BlockedAnchorY);
                        if (distBlocked < minDistBlocked) continue;

                        if (requireSameEscapeSide
                            && ((cx - mem.BlockedAnchorX) * (mem.EscapeEndX - mem.BlockedAnchorX)
                                + (cy - mem.BlockedAnchorY) * (mem.EscapeEndY - mem.BlockedAnchorY)) <= 0.0)
                            continue;

                        if (enforceDirCheck)
                        {
                            double cdx = cx - botX, cdy = cy - botY;
                            double clen = Math.Sqrt(cdx * cdx + cdy * cdy);
                            if (clen > 1e-3 && ((cdx / clen) * mem.FailedDirX + (cdy / clen) * mem.FailedDirY) >= 0.85)
                                continue;
                        }

                        bool hullClear = true;
                        if (tryTraceWall != null)
                        {
                            bool wallClear = IsLineClearForSteering(
                                botX, botY, botZ, cx, cy, cz, tryTraceWall, tryTraceNavHull, out hullClear);
                            if (!wallClear) continue;
                            if (foundAltHull && !hullClear) continue;
                        }

                        double score = Dist2D(cx, cy, mem.EscapeEndX, mem.EscapeEndY) * 0.6
                            + Dist2D(cx, cy, botX, botY) * 0.4
                            - Math.Min(distBlocked, 72.0) * 0.35;
                        if (!foundAlt || (hullClear && !foundAltHull) || (hullClear == foundAltHull && score < bestScore))
                        {
                            foundAlt = true;
                            foundAltHull = hullClear;
                            bestScore = score;
                            bestCx = cx;
                            bestCy = cy;
                            bestCz = cz;
                        }
                    }

                    if (foundAlt)
                    {
                        tgtX = bestCx;
                        tgtY = bestCy;
                        tgtZ = bestCz;
                        usedPostRecoveryAltTarget = true;
                    }
                }
            }
        }

        // MOV-01 (P1): Proactive Obstacle-Aware Portal Target Selection (100% generico, multi-mapa).
        // Quando o midpoint do portal esta obstruido (parede/hull ou memoria de obstaculo adjacente / contato fisico),
        // tenta (A) ponto lateral livre na mesma aresta do portal e (B) contorno local de 2 segmentos
        // dentro do corredor certificado — mantendo signedDist/lateralCoord ancorados ao portal real.
        float portalRefX = tgtX, portalRefY = tgtY, portalRefZ = tgtZ;
        bool usedProactiveDetourWaypoint = false;
        bool curAreaOnRouteEarly = currentNavAreaId <= 0
            || currentNavAreaId == srcArea
            || currentNavAreaId == dstArea
            || Array.IndexOf(areas, currentNavAreaId) >= Math.Max(0, idx - 2);
        if (effSrcArea == srcArea
            && hasPortal
            && (tryTraceWall != null || recentObstacleMemory.HasValue)
            && !usedPostRecoveryAltTarget)
        {
            bool hasActiveObsMem = recentObstacleMemory is { } rObs
                && rObs.IsActive(currentTick, botX, botY, maxActiveDistU: 96.0);
            var obsMemVal = hasActiveObsMem ? recentObstacleMemory!.Value : default;

            bool DirectSegmentHitsObstacleMem(float ax, float ay, float bx, float by)
            {
                if (!hasActiveObsMem) return false;
                double toCandX = bx - ax, toCandY = by - ay;
                double toObsX = obsMemVal.AnchorX - ax, toObsY = obsMemVal.AnchorY - ay;
                if ((toCandX * toObsX + toCandY * toObsY) <= 0.0) return false;
                double distStartObs = Dist2D(ax, ay, obsMemVal.AnchorX, obsMemVal.AnchorY);
                double hitRadius = Math.Min(18.0, Math.Max(8.0, distStartObs * 0.88));
                return PositioningV4CorridorSteeringController.PointToSegmentDistance2D(
                    obsMemVal.AnchorX, obsMemVal.AnchorY, ax, ay, bx, by) < hitRadius;
            }

            bool directWallClear = IsLineClearForSteering(
                botX, botY, botZ, tgtX, tgtY, tgtZ, tryTraceWall, tryTraceNavHull, out bool directHullClear);
            bool directObsBlocked = DirectSegmentHitsObstacleMem(botX, botY, tgtX, tgtY);

            if (!directWallClear || !directHullClear || directObsBlocked)
            {
                bool foundEdgeAlt = false;
                bool foundEdgeAltHull = false;
                double bestEdgeScore = double.MaxValue;
                float edgeAltX = tgtX, edgeAltY = tgtY, edgeAltZ = tgtZ;
                float npX = 0f, npY = 0f;
                bool hasNextHopMid = (idx + 2) < areas.Length
                    && nav.TryGetPortalMidpoint(dstArea, areas[idx + 2], out npX, out npY, out _);

                bool hasSeg = nav.TryGetPortalSegment(srcArea, dstArea, out float psx0, out float psy0, out float psz0, out float psx1, out float psy1, out float psz1);
                if (hasSeg)
                {
                    double segLen = Dist2D(psx0, psy0, psx1, psy1);
                    if (segLen > 2.0 * PositioningV4CorridorSteeringController.HullHalfWidthUnits + 8.0)
                    {
                        double tMin = Math.Clamp(PositioningV4CorridorSteeringController.HullHalfWidthUnits / segLen, 0.08, 0.45);
                        double tMax = 1.0 - tMin;
                        Span<double> fracs = stackalloc double[6] { 0.25, 0.75, 0.15, 0.85, tMin, tMax };
                        for (int fi = 0; fi < fracs.Length; fi++)
                        {
                            double t = Math.Clamp(fracs[fi], tMin, tMax);
                            float cx = (float)(psx0 + (psx1 - psx0) * t);
                            float cy = (float)(psy0 + (psy1 - psy0) * t);
                            float cz = (float)(psz0 + (psz1 - psz0) * t);
                            if (hasSrc && hasDst && ((cx - avSrc.Cx) * nx + (cy - avSrc.Cy) * ny) < -4.0)
                                continue;
                            if (DirectSegmentHitsObstacleMem(botX, botY, cx, cy))
                                continue;
                            bool wc = IsLineClearForSteering(botX, botY, botZ, cx, cy, cz, tryTraceWall, tryTraceNavHull, out bool hc);
                            if (!wc) continue;
                            if (foundEdgeAltHull && !hc) continue;
                            double score = Dist2D(botX, botY, cx, cy)
                                + Dist2D(cx, cy, portalRefX, portalRefY) * 0.25
                                + (hasNextHopMid ? Dist2D(cx, cy, npX, npY) * 0.15 : 0.0);
                            if (!foundEdgeAlt || (hc && !foundEdgeAltHull) || (hc == foundEdgeAltHull && score < bestEdgeScore))
                            {
                                foundEdgeAlt = true;
                                foundEdgeAltHull = hc;
                                bestEdgeScore = score;
                                edgeAltX = cx;
                                edgeAltY = cy;
                                edgeAltZ = cz;
                            }
                        }
                    }
                }

                if (foundEdgeAlt && (foundEdgeAltHull || !directWallClear || directObsBlocked))
                {
                    tgtX = edgeAltX;
                    tgtY = edgeAltY;
                    tgtZ = edgeAltZ;
                    usedPostRecoveryAltTarget = true;
                }
                else if (!directWallClear || directObsBlocked || !foundEdgeAltHull)
                {
                    // Passo B: contorno local de 2 segmentos dentro do corredor certificado (resolve quinas em L/T e side-pockets).
                    double ldx = portalRefX - botX, ldy = portalRefY - botY;
                    double lLen = Math.Sqrt(ldx * ldx + ldy * ldy);
                    double perpX = lLen > 1e-3 ? (-ldy / lLen) : -ny;
                    double perpY = lLen > 1e-3 ? (ldx / lLen) : nx;
                    int prevAreaAllow = idx > 0 ? areas[idx - 1] : -1;
                    int next2AreaAllow = (idx + 2) < areas.Length ? areas[idx + 2] : -1;

                    Span<double> pOffs = stackalloc double[16] { 24.0, -24.0, 36.0, -36.0, 56.0, -56.0, 24.0, -24.0, 36.0, -36.0, 24.0, -24.0, 36.0, -36.0, 48.0, -48.0 };
                    Span<double> nOffs = stackalloc double[16] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 24.0, 24.0, 24.0, 24.0, -24.0, -24.0, -32.0, -32.0, -24.0, -24.0 };
                    Span<float> extraCandX = stackalloc float[2];
                    Span<float> extraCandY = stackalloc float[2];
                    int extraCandCount = 0;
                    if (!curAreaOnRouteEarly && hasSrc)
                    {
                        double sdx = avSrc.Cx - botX, sdy = avSrc.Cy - botY;
                        double sLen = Math.Sqrt(sdx * sdx + sdy * sdy);
                        if (sLen >= 18.0)
                        {
                            extraCandX[extraCandCount] = avSrc.Cx;
                            extraCandY[extraCandCount] = avSrc.Cy;
                            extraCandCount++;
                            if (sLen > 30.0)
                            {
                                extraCandX[extraCandCount] = (float)(botX + (sdx / sLen) * 24.0);
                                extraCandY[extraCandCount] = (float)(botY + (sdy / sLen) * 24.0);
                                extraCandCount++;
                            }
                        }
                    }

                    bool foundWp = false;
                    bool foundWpHull = false;
                    double bestWpScore = double.MaxValue;
                    float bestWpX = tgtX, bestWpY = tgtY, bestWpZ = tgtZ;

                    Span<float> pChecksX = stackalloc float[3];
                    Span<float> pChecksY = stackalloc float[3];
                    Span<float> pChecksZ = stackalloc float[3];
                    int pCheckCount = 1;
                    pChecksX[0] = portalRefX; pChecksY[0] = portalRefY; pChecksZ[0] = portalRefZ;
                    if (hasSeg)
                    {
                        pChecksX[1] = (float)(psx0 + (psx1 - psx0) * 0.25); pChecksY[1] = (float)(psy0 + (psy1 - psy0) * 0.25); pChecksZ[1] = (float)(psz0 + (psz1 - psz0) * 0.25);
                        pChecksX[2] = (float)(psx0 + (psx1 - psx0) * 0.75); pChecksY[2] = (float)(psy0 + (psy1 - psy0) * 0.75); pChecksZ[2] = (float)(psz0 + (psz1 - psz0) * 0.75);
                        pCheckCount = 3;
                    }

                    int totalCands = pOffs.Length + extraCandCount;
                    for (int ci = 0; ci < totalCands; ci++)
                    {
                        float wx, wy;
                        if (ci < pOffs.Length)
                        {
                            wx = (float)(botX + perpX * pOffs[ci] + nx * nOffs[ci]);
                            wy = (float)(botY + perpY * pOffs[ci] + ny * nOffs[ci]);
                        }
                        else
                        {
                            wx = extraCandX[ci - pOffs.Length];
                            wy = extraCandY[ci - pOffs.Length];
                        }
                        if (Dist2D(botX, botY, wx, wy) < 18.0) continue;
                        var proj = nav.ProjectPoint(wx, wy, botZ, 32.0f);
                        if (!proj.IsValid || Math.Abs(proj.ProjectedZ - botZ) > 24.0) continue;
                        bool inAllowedCorridor = proj.AreaId == srcArea || proj.AreaId == dstArea
                            || (prevAreaAllow > 0 && proj.AreaId == prevAreaAllow)
                            || (next2AreaAllow > 0 && proj.AreaId == next2AreaAllow);
                        if (!inAllowedCorridor && hasSrc && Math.Abs(proj.ProjectedZ - botZ) <= 20.0
                            && Array.IndexOf(avSrc.Connections, proj.AreaId) >= 0)
                        {
                            var hopEdge = nav.EvaluateDirectedEdgeTraversability(srcArea, proj.AreaId, allowExplicitSpecialTransition: false);
                            double hopPw = nav.GetPortalWidth(srcArea, proj.AreaId);
                            if (hopEdge.Traversable
                                && hopEdge.Status != DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition
                                && (hopPw < 0.0 || hopPw >= PositioningV3SegmentCertifier.MinPortalWidthUnits))
                            {
                                inAllowedCorridor = true;
                            }
                        }
                        if (!inAllowedCorridor) continue;
                        float wz = proj.ProjectedZ;
                        if (DirectSegmentHitsObstacleMem(botX, botY, wx, wy)) continue;
                        bool leg1Wall = IsLineClearForSteering(botX, botY, botZ, wx, wy, wz, tryTraceWall, tryTraceNavHull, out bool leg1Hull);
                        if (!leg1Wall) continue;

                        for (int pi = 0; pi < pCheckCount; pi++)
                        {
                            float px = pChecksX[pi], py = pChecksY[pi], pz = pChecksZ[pi];
                            if (DirectSegmentHitsObstacleMem(wx, wy, px, py)) continue;
                            bool leg2Wall = IsLineClearForSteering(wx, wy, wz, px, py, pz, tryTraceWall, tryTraceNavHull, out bool leg2Hull);
                            if (!leg2Wall) continue;
                            bool bothHull = leg1Hull && leg2Hull;
                            if (foundWpHull && !bothHull) continue;
                            double score = Dist2D(botX, botY, wx, wy) + Dist2D(wx, wy, px, py);
                            if (!foundWp || (bothHull && !foundWpHull) || (bothHull == foundWpHull && score < bestWpScore))
                            {
                                foundWp = true;
                                foundWpHull = bothHull;
                                bestWpScore = score;
                                bestWpX = wx;
                                bestWpY = wy;
                                bestWpZ = wz;
                            }
                        }
                    }

                    if (foundWp && (!directWallClear || directObsBlocked || foundWpHull))
                    {
                        tgtX = bestWpX;
                        tgtY = bestWpY;
                        tgtZ = bestWpZ;
                        usedProactiveDetourWaypoint = true;
                    }
                    else if (foundEdgeAlt && (foundEdgeAltHull || !directWallClear || directObsBlocked))
                    {
                        tgtX = edgeAltX;
                        tgtY = edgeAltY;
                        tgtZ = edgeAltZ;
                        usedPostRecoveryAltTarget = true;
                    }
                }
            }
        }

        // Distancia assinada ao plano do portal real (>0 = ja atravessou na direcao source -> destination)
        double relX = botX - portalRefX;
        double relY = botY - portalRefY;
        double signedDist = relX * nx + relY * ny;
        // Coordenada lateral perpendicular a normal do portal
        double lateralCoord = Math.Abs(-relX * ny + relY * nx);
        double portalWidth = nav.GetPortalWidth(srcArea, dstArea);
        double safeLateralLimit = portalWidth > 0.0 ? Math.Max(36.0, portalWidth * 0.65) : 64.0;
        double dz = Math.Abs(botZ - portalRefZ);
        // 2B.12-R4 + 2B.12-R6 + MOV-01 (Onda 4.3): Soleiras/degraus caminhaveis dentro de sv_stepsize (4.0u..18.0u).
        // Exige degrau topologico real (navEdgeDeltaZ >= 1.5u) ou aproximacao fisica de degrau (>= 5.0u em <= 56u),
        // eliminando falsos positivos em piso plano onde o NavMesh fica +3.5u..+5.7u acima do AbsOrigin.Z (ex: 389->504).
        double navEdgeDeltaZ = hasEffSrc && hasDst ? (avDst.Cz - avEffSrc.Cz) : (portalRefZ - botZ);
        double dist2DToPortalEarly = Dist2D(botX, botY, portalRefX, portalRefY);
        double stepDeltaZ = Math.Max(portalRefZ - botZ, hasDst ? (avDst.Cz - botZ) : 0.0);
        bool permissibleStep = stepDeltaZ >= 4.0 && stepDeltaZ <= 18.0
            && (navEdgeDeltaZ >= 1.5 || (dist2DToPortalEarly <= 56.0 && (tgtZ - botZ) >= 5.0));

        // Verificar se bot pertence ao corredor certificado (area atual na lista ou proxima de src/dst)
        bool currentAreaOnCertifiedRoute = currentNavAreaId <= 0
            || currentNavAreaId == srcArea
            || currentNavAreaId == dstArea
            || Array.IndexOf(areas, currentNavAreaId) >= Math.Max(0, idx - 2);
        bool botInCorridor = currentAreaOnCertifiedRoute
            || (hasSrc && Dist2D(botX, botY, avSrc.Cx, avSrc.Cy) <= CorridorContainMarginU)
            || (hasDst && Dist2D(botX, botY, avDst.Cx, avDst.Cy) <= CorridorContainMarginU);

        // Regra 4 (2B.12-R3 + 2B.12-R5): PROIBIDO avancar apenas por distance2D <= 56u atras do plano do portal!
        // Avanca quando:
        //   (a) currentNavAreaId == dstArea, OU
        //   (a2) Forward-Nearest Snap seguro (2B.12-R5): bot cruzou fatia minuscula de rampa (ex: 789->788->786)
        //        caindo diretamente em areas[idx+2..idx+3] dentro da mesma fase (sem nunca pular choke estreito!), OU
        //   (b) signedDist >= 8.0u && lateralCoord <= safeLateralLimit && dz <= AllowedVerticalDeltaU && botInCorridor
        if (currentNavAreaId == dstArea)
        {
            return new(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED,
                idx, idx + 1, PortalAdvanced: true, AdvancementReason: "DESTINATION_NAV_AREA_REACHED",
                TargetX: tgtX, TargetY: tgtY, TargetZ: tgtZ,
                PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                LateralPortalCoordU: Math.Round(lateralCoord, 2),
                SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                UseCertifiedLocalPortalTargetOnly: false,
                CertifiedPortalConditionsValid: botInCorridor && hasPortal,
                PermissibleStepAhead: permissibleStep);
        }

        // Forward-Nearest Snap (max +3 areas curtas, somente se todos os portais intermediarios >= 24u = nenhum choke!)
        for (int look = idx + 2; look <= Math.Min(areas.Length - 1, idx + 3); look++)
        {
            if (currentNavAreaId == areas[look])
            {
                bool anyNarrow = false;
                for (int k = idx; k < look; k++)
                {
                    double pw = nav.GetPortalWidth(areas[k], areas[k + 1]);
                    if (pw >= 0.0 && pw < PositioningV3SegmentCertifier.MinPortalWidthUnits)
                    {
                        anyNarrow = true;
                        break;
                    }
                }
                if (!anyNarrow)
                {
                    return new(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED,
                        idx, look, PortalAdvanced: true, AdvancementReason: "FORWARD_NEAREST_AREA_SNAP_NO_CHOKE",
                        TargetX: tgtX, TargetY: tgtY, TargetZ: tgtZ,
                        PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                        LateralPortalCoordU: Math.Round(lateralCoord, 2),
                        SourceAreaId: srcArea, DestinationAreaId: areas[look], PortalDigest: portalDigest,
                        UseCertifiedLocalPortalTargetOnly: false,
                        CertifiedPortalConditionsValid: true,
                        PermissibleStepAhead: permissibleStep);
                }
                // M3: Se o bot ja cruzou fisicamente alem do plano e esta dentro de areas[look] na mesma fase
                // (ex.: overshoot sobre fatia minuscula de choke), confirma snap seguro sem retornar para tras,
                // exigindo effSrcArea == srcArea, lateralCoord dentro do limite seguro e arestas intermediarias validas.
                if (effSrcArea == srcArea
                    && signedDist >= PortalPlaneCrossingMinU
                    && lateralCoord <= safeLateralLimit
                    && dz <= AllowedVerticalDeltaU
                    && nav.TryGetAreaView(areas[look], out var avLook)
                    && Math.Abs(botZ - avLook.Cz) <= 24.0)
                {
                    bool allIntermediateValid = true;
                    for (int k = idx; k < look; k++)
                    {
                        var edgeEval = nav.EvaluateDirectedEdgeTraversability(areas[k], areas[k + 1], allowExplicitSpecialTransition: false);
                        if (!edgeEval.Traversable || edgeEval.Status == DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition)
                        {
                            allIntermediateValid = false;
                            break;
                        }
                    }
                    if (allIntermediateValid)
                    {
                        return new(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED,
                            idx, look, PortalAdvanced: true, AdvancementReason: "FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW",
                            TargetX: tgtX, TargetY: tgtY, TargetZ: tgtZ,
                            PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                            LateralPortalCoordU: Math.Round(lateralCoord, 2),
                            SourceAreaId: srcArea, DestinationAreaId: areas[look], PortalDigest: portalDigest,
                            UseCertifiedLocalPortalTargetOnly: false,
                            CertifiedPortalConditionsValid: true,
                            PermissibleStepAhead: permissibleStep);
                    }
                }
                break;
            }
        }

        // MOV-RC1 + P1 #5: Nunca avanca portal por plano quando:
        // - projecao confirma que ainda esta em srcArea, OU
        // - esta fora da rota certificada, OU
        // - houve redirect (effSrcArea != srcArea, ex.: recuo para areas[idx-1]), OU
        // - projecao NavMesh indisponivel/off-nav (currentNavAreaId <= 0).
        bool physicallyStillInSrcArea = currentNavAreaId > 0 && currentNavAreaId == srcArea;
        if (!physicallyStillInSrcArea
            && effSrcArea == srcArea
            && currentNavAreaId > 0
            && currentAreaOnCertifiedRoute
            && signedDist >= PortalPlaneCrossingMinU
            && lateralCoord <= safeLateralLimit
            && dz <= AllowedVerticalDeltaU
            && botInCorridor)
        {
            return new(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED,
                idx, idx + 1, PortalAdvanced: true, AdvancementReason: "PORTAL_PLANE_CROSSED_FORWARD",
                TargetX: tgtX, TargetY: tgtY, TargetZ: tgtZ,
                PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                LateralPortalCoordU: Math.Round(lateralCoord, 2),
                SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                UseCertifiedLocalPortalTargetOnly: false,
                CertifiedPortalConditionsValid: true,
                PermissibleStepAhead: permissibleStep);
        }

        // M3: Overshoot fisico fora da rota certificada (ex.: pulou sobre fatia minuscula e caiu em area adjacente).
        // Nao avanca NavAreaIndex artificialmente; busca reconexao caminhavel segura adiante, retorno a srcArea ou falha fail-closed.
        if (!currentAreaOnCertifiedRoute
            && currentNavAreaId > 0
            && effSrcArea == srcArea
            && signedDist >= PortalPlaneCrossingMinU)
        {
            // Guarda de travessia aerea (100% generica): enquanto o bot estiver no ar dentro da envoltoria
            // estrita do corredor, a projecao XY pode cair em trim elevado adjacente. Aguarda o pouso para avaliar o chao real.
            if (MathF.Abs(botVelZ) >= 15.0f
                && MathF.Abs(botVelZ) <= 350.0f
                && botInCorridor
                && dz <= AllowedVerticalDeltaU
                && dist2DToPortalEarly <= 96.0)
            {
                float airX = hasDst ? avDst.Cx : portalRefX;
                float airY = hasDst ? avDst.Cy : portalRefY;
                float airZ = hasDst ? avDst.Cz : portalRefZ;
                return new(PositioningV4PortalTraversalState.PORTAL_CROSSING,
                    idx, idx, PortalAdvanced: false, AdvancementReason: "AIRBORNE_PORTAL_CROSSING",
                    TargetX: airX, TargetY: airY, TargetZ: airZ,
                    PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                    LateralPortalCoordU: Math.Round(lateralCoord, 2),
                    SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                    UseCertifiedLocalPortalTargetOnly: true,
                    CertifiedPortalConditionsValid: true,
                    PermissibleStepAhead: permissibleStep,
                    OffRouteOvershootRejoin: false);
            }

            // Pass 0 exige portal compartilhado real (TryGetPortalMidpoint — evita vertice degenerado como ponte).
            // Pass 1 aceita boundary bridge somente com alinhamento nao-regressivo na direcao do portal.
            for (int rejoinPass = 0; rejoinPass < 2; rejoinPass++)
            {
                for (int rejoinIdx = idx + 2; rejoinIdx <= Math.Min(areas.Length - 1, idx + 4); rejoinIdx++)
                {
                    int rejArea = areas[rejoinIdx];
                    var rejEdge = nav.EvaluateDirectedEdgeTraversability(currentNavAreaId, rejArea, allowExplicitSpecialTransition: false);
                    if (!rejEdge.Traversable || rejEdge.Status == DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition)
                        continue;
                    double rejPw = nav.GetPortalWidth(currentNavAreaId, rejArea);
                    if (rejPw >= 0.0 && rejPw < PositioningV3SegmentCertifier.MinPortalWidthUnits)
                        continue;
                    if (!nav.TryGetAreaView(rejArea, out var avRej))
                        continue;
                    double dzDown = botZ - avRej.Cz;
                    bool zOk = Math.Abs(dzDown) <= 24.0 || (dzDown > 24.0 && dzDown <= 48.0);
                    if (!zOk || Dist2D(botX, botY, avRej.Cx, avRej.Cy) > CorridorContainMarginU)
                        continue;

                    float rejX, rejY, rejZ;
                    if (rejoinPass == 0)
                    {
                        if (!nav.TryGetPortalMidpoint(currentNavAreaId, rejArea, out rejX, out rejY, out rejZ))
                            continue;
                    }
                    else
                    {
                        if (!nav.TryGetClosestBoundaryBridgePoint(currentNavAreaId, rejArea, out rejX, out rejY, out rejZ))
                        {
                            rejX = avRej.Cx; rejY = avRej.Cy; rejZ = avRej.Cz;
                        }
                        if ((rejX - botX) * nx + (rejY - botY) * ny < -4.0)
                            continue;
                    }
                    if (tryTraceWall != null && !IsLineClearForSteering(botX, botY, botZ, rejX, rejY, rejZ, tryTraceWall, tryTraceNavHull, out _))
                        continue;

                    return new(PositioningV4PortalTraversalState.PORTAL_ALIGNMENT,
                        idx, idx, PortalAdvanced: false, AdvancementReason: "OFF_ROUTE_OVERSHOOT_REJOIN",
                        TargetX: rejX, TargetY: rejY, TargetZ: rejZ,
                        PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                        LateralPortalCoordU: Math.Round(lateralCoord, 2),
                        SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                        UseCertifiedLocalPortalTargetOnly: true,
                        CertifiedPortalConditionsValid: true,
                        PermissibleStepAhead: permissibleStep,
                        OffRouteOvershootRejoin: true);
                }
            }

            // Fallback restrito de descida de trim/meio-fio adjacente diretamente sobre dstArea no piso abaixo.
            // Estritamente fail-closed: exige confirmacao explicita de linha livre (tryTraceWall != null) e sem mureta baixa.
            if (hasDst
                && tryTraceWall != null
                && botZ > avDst.Cz + 6.0f
                && (botZ - avDst.Cz) <= 48.0f
                && Dist2D(botX, botY, avDst.Cx, avDst.Cy) <= 96.0
                && IsLineClearForSteering(botX, botY, botZ, avDst.Cx, avDst.Cy, avDst.Cz, tryTraceWall, tryTraceNavHull, out _))
            {
                return new(PositioningV4PortalTraversalState.PORTAL_ALIGNMENT,
                    idx, idx, PortalAdvanced: false, AdvancementReason: "OFF_ROUTE_OVERSHOOT_REJOIN",
                    TargetX: avDst.Cx, TargetY: avDst.Cy, TargetZ: avDst.Cz,
                    PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                    LateralPortalCoordU: Math.Round(lateralCoord, 2),
                    SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                    UseCertifiedLocalPortalTargetOnly: true,
                    CertifiedPortalConditionsValid: true,
                    PermissibleStepAhead: permissibleStep,
                    OffRouteOvershootRejoin: true);
            }

            if (hasSrc)
            {
                var retEdge = nav.EvaluateDirectedEdgeTraversability(currentNavAreaId, srcArea, allowExplicitSpecialTransition: false);
                double retPw = nav.GetPortalWidth(currentNavAreaId, srcArea);
                if (retEdge.Traversable
                    && retEdge.Status != DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition
                    && (retPw < 0.0 || retPw >= PositioningV3SegmentCertifier.MinPortalWidthUnits)
                    && Math.Abs(botZ - avSrc.Cz) <= 24.0)
                {
                    float retX = avSrc.Cx, retY = avSrc.Cy, retZ = avSrc.Cz;
                    if (nav.TryGetPortalMidpoint(currentNavAreaId, srcArea, out float rmx, out float rmy, out float rmz))
                    {
                        retX = rmx; retY = rmy; retZ = rmz;
                    }
                    else if (nav.TryGetClosestBoundaryBridgePoint(currentNavAreaId, srcArea, out float rbx, out float rby, out float rbz))
                    {
                        retX = rbx; retY = rby; retZ = rbz;
                    }
                    return new(PositioningV4PortalTraversalState.PORTAL_ALIGNMENT,
                        idx, idx, PortalAdvanced: false, AdvancementReason: "OFF_ROUTE_RETURN_TO_SRC",
                        TargetX: retX, TargetY: retY, TargetZ: retZ,
                        PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                        LateralPortalCoordU: Math.Round(lateralCoord, 2),
                        SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                        UseCertifiedLocalPortalTargetOnly: true,
                        CertifiedPortalConditionsValid: true,
                        PermissibleStepAhead: permissibleStep,
                        OffRouteOvershootRejoin: false);
                }
            }

            return new(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED,
                idx, idx, PortalAdvanced: false, AdvancementReason: "OFF_ROUTE_UNRECOVERABLE",
                TargetX: botX, TargetY: botY, TargetZ: botZ,
                PortalPlaneSignedDistU: Math.Round(signedDist, 2),
                LateralPortalCoordU: Math.Round(lateralCoord, 2),
                SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
                UseCertifiedLocalPortalTargetOnly: true,
                CertifiedPortalConditionsValid: false,
                PermissibleStepAhead: false,
                OffRouteOvershootRejoin: false);
        }

        // Ainda nao cruzou o plano do portal -> determinar estado local e usar SOMENTE alvo local certificado do portal atual!
        // Em PORTAL_ENTRY / PORTAL_CROSSING (<= 48u do plano), projeta o alvo +28u atraves da normal de saida
        // SOMENTE quando nao esta preso lateralmente na srcArea com signedDist >= 0 (areas triangulares/diagonais).
        double dist2DToPortal = Dist2D(botX, botY, tgtX, tgtY);
        var state = signedDist >= 0.0
            ? PositioningV4PortalTraversalState.PORTAL_CROSSING
            : (dist2DToPortal <= 48.0 ? PositioningV4PortalTraversalState.PORTAL_ENTRY
                : (dist2DToPortal <= 110.0 ? PositioningV4PortalTraversalState.PORTAL_ALIGNMENT
                    : PositioningV4PortalTraversalState.PORTAL_APPROACH));

        float steerTgtX = tgtX, steerTgtY = tgtY, steerTgtZ = tgtZ;
        if (usedProactiveDetourWaypoint)
        {
            // MOV-01 (P1): mantem o waypoint intermediario livre de obstaculo sem projetar +28u de volta na quina.
            steerTgtX = tgtX;
            steerTgtY = tgtY;
            steerTgtZ = tgtZ;
        }
        else if (usedPostRecoveryAltTarget)
        {
            // M1: Ao usar ponto lateral alternativo pos-recovery, NAO projeta +28u cegamente
            // de volta para o obstaculo central; avanca no maximo +12u se projetar dentro de srcArea/dstArea.
            if (!physicallyStillInSrcArea)
            {
                float advX = (float)(tgtX + nx * 12.0);
                float advY = (float)(tgtY + ny * 12.0);
                var advProj = nav.ProjectPoint(advX, advY, tgtZ, 32.0f);
                if (advProj.IsValid && (advProj.AreaId == srcArea || advProj.AreaId == dstArea))
                {
                    steerTgtX = advX;
                    steerTgtY = advY;
                    steerTgtZ = advProj.ProjectedZ;
                }
            }
        }
        else if (physicallyStillInSrcArea && signedDist >= 0.0)
        {
            // Desvio lateral ainda dentro de srcArea: mira no portal real de entrada (sem projetar +28u na parede)
            if (hasPortal)
            {
                steerTgtX = tgtX;
                steerTgtY = tgtY;
                steerTgtZ = tgtZ;
            }
            else if (hasDst)
            {
                steerTgtX = avDst.Cx;
                steerTgtY = avDst.Cy;
                steerTgtZ = avDst.Cz;
            }
        }
        else if (state == PositioningV4PortalTraversalState.PORTAL_ENTRY || state == PositioningV4PortalTraversalState.PORTAL_CROSSING)
        {
            if (hasDst)
            {
                steerTgtX = (float)(tgtX + nx * 28.0);
                steerTgtY = (float)(tgtY + ny * 28.0);
                steerTgtZ = avDst.Cz;
            }
            else
            {
                steerTgtX = (float)(tgtX + nx * 28.0);
                steerTgtY = (float)(tgtY + ny * 28.0);
            }
        }

        return new(state, idx, idx, PortalAdvanced: false, AdvancementReason: "HOLD_CURRENT",
            TargetX: steerTgtX, TargetY: steerTgtY, TargetZ: steerTgtZ,
            PortalPlaneSignedDistU: Math.Round(signedDist, 2),
            LateralPortalCoordU: Math.Round(lateralCoord, 2),
            SourceAreaId: srcArea, DestinationAreaId: dstArea, PortalDigest: portalDigest,
            UseCertifiedLocalPortalTargetOnly: true,
            CertifiedPortalConditionsValid: botInCorridor && currentAreaOnCertifiedRoute && (hasPortal || hasDst),
            PermissibleStepAhead: permissibleStep);
    }

    private static bool IsLineClearForSteering(
        float ax, float ay, float az,
        float bx, float by, float bz,
        Func<float, float, float, float, float, float, bool?>? tryTraceWall,
        Func<float, float, float, float, float, float, bool?>? tryTraceNavHull,
        out bool hullClear)
    {
        hullClear = true;
        if (tryTraceWall == null) return true;
        float dzSeg = bz - az;
        bool wallClear;
        if (dzSeg > 6.5f)
        {
            float traceAz = MathF.Max(az + 19.0f, bz + 4.0f);
            wallClear = tryTraceWall(ax, ay, traceAz, bx, by, bz + 24.0f) == false;
        }
        else if (dzSeg < -6.5f)
        {
            wallClear = tryTraceWall(ax, ay, az + 24.0f, bx, by, bz + 24.0f) == false
                && tryTraceWall(ax, ay, az + 19.0f, bx, by, MathF.Max(az + 19.0f, bz + 24.0f)) == false;
        }
        else
        {
            wallClear = tryTraceWall(ax, ay, az + 24.0f, bx, by, bz + 24.0f) == false;
            if (wallClear && MathF.Abs(dzSeg) <= 6.5f)
            {
                wallClear = tryTraceWall(ax, ay, az + 19.0f, bx, by, az + 19.0f) == false;
            }
        }
        if (!wallClear)
        {
            hullClear = false;
            return false;
        }
        hullClear = tryTraceNavHull == null || tryTraceNavHull(ax, ay, az, bx, by, bz) == false;
        return true;
    }

    private string ComputePortalDigest(string phaseRouteHash, int srcArea, int dstArea)
    {
        string payload = $"{_mapId}|{_navMeshSha256}|{phaseRouteHash}|{srcArea}->{dstArea}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant()[..16];
    }

    private static double Dist2D(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));
}
