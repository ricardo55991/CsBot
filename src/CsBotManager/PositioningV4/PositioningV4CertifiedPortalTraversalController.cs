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
    bool PermissibleStepAhead);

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
        int currentNavAreaId)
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

        float tgtX = hasPortal ? pmx : (hasDst ? avDst.Cx : botX);
        float tgtY = hasPortal ? pmy : (hasDst ? avDst.Cy : botY);
        float tgtZ = hasPortal ? pmz : (hasDst ? avDst.Cz : botZ);

        // Normal unitaria source -> destination
        double nx = hasSrc && hasDst ? (avDst.Cx - avSrc.Cx) : (tgtX - botX);
        double ny = hasSrc && hasDst ? (avDst.Cy - avSrc.Cy) : (tgtY - botY);
        double nlen = Math.Sqrt(nx * nx + ny * ny);
        if (nlen > 1e-4) { nx /= nlen; ny /= nlen; } else { nx = 1.0; ny = 0.0; }

        // 2B.12-R4: Em areas triangulares/inclinadas (ex: 757->981), se o midpoint de AABB overlap
        // cair atras de avSrc.Centroid na direcao da rota, usar centroide de dstArea para evitar inversao 180!
        if (hasPortal && hasSrc && hasDst)
        {
            double fwdDot = (tgtX - avSrc.Cx) * nx + (tgtY - avSrc.Cy) * ny;
            if (fwdDot < -4.0)
            {
                tgtX = avDst.Cx; tgtY = avDst.Cy; tgtZ = avDst.Cz;
            }
        }

        // Distancia assinada ao plano do portal (>0 = ja atravessou na direcao source -> destination)
        double relX = botX - tgtX;
        double relY = botY - tgtY;
        double signedDist = relX * nx + relY * ny;
        // Coordenada lateral perpendicular a normal do portal
        double lateralCoord = Math.Abs(-relX * ny + relY * nx);
        double portalWidth = nav.GetPortalWidth(srcArea, dstArea);
        double safeLateralLimit = portalWidth > 0.0 ? Math.Max(36.0, portalWidth * 0.65) : 64.0;
        double dz = Math.Abs(botZ - tgtZ);
        // 2B.12-R4 + 2B.12-R6: Soleiras/degraus caminhaveis dentro de sv_stepsize (2.0u..18.0u, ex: +5.5u em X=-936
        // B Apps 611->693 e +2.5u no degrau T-Spawn 786->785) exigem step-up sob ApplyIsolatedMoveTo; nunca > 18u!
        double stepDeltaZ = Math.Max(tgtZ - botZ, hasDst ? (avDst.Cz - botZ) : 0.0);
        bool permissibleStep = stepDeltaZ >= 2.0 && stepDeltaZ <= 18.0;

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
                break;
            }
        }

        if (signedDist >= PortalPlaneCrossingMinU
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

        // Ainda nao cruzou o plano do portal -> determinar estado local e usar SOMENTE alvo local certificado do portal atual!
        // Em PORTAL_ENTRY / PORTAL_CROSSING (<= 48u do plano), projeta o alvo +28u atraves da normal de saida
        // (ou centroide de dstArea) para que ApplyIsolatedMoveTo (cutoff 6u) puxe o bot atraves do plano do portal!
        double dist2DToPortal = Dist2D(botX, botY, tgtX, tgtY);
        var state = signedDist >= 0.0
            ? PositioningV4PortalTraversalState.PORTAL_CROSSING
            : (dist2DToPortal <= 48.0 ? PositioningV4PortalTraversalState.PORTAL_ENTRY
                : (dist2DToPortal <= 110.0 ? PositioningV4PortalTraversalState.PORTAL_ALIGNMENT
                    : PositioningV4PortalTraversalState.PORTAL_APPROACH));

        float steerTgtX = tgtX, steerTgtY = tgtY, steerTgtZ = tgtZ;
        if (state == PositioningV4PortalTraversalState.PORTAL_ENTRY || state == PositioningV4PortalTraversalState.PORTAL_CROSSING)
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

    private string ComputePortalDigest(string phaseRouteHash, int srcArea, int dstArea)
    {
        string payload = $"{_mapId}|{_navMeshSha256}|{phaseRouteHash}|{srcArea}->{dstArea}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant()[..16];
    }

    private static double Dist2D(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));
}
