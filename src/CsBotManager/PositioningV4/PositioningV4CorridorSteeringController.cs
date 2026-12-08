using System;

namespace CsBotManager.PositioningV4;

public sealed record CorridorSteeringStepResult(
    int NextAreaIndex,
    bool TopologicalProgressMade,
    string ProgressReason,
    bool PhaseDestinationReached,
    float SteerX,
    float SteerY,
    float SteerZ,
    string CurrentPortalLabel,
    string? ActiveChokeFrontierId,
    string? NextChokeFrontierId,
    double RemainingDist2DToRiskU,
    bool PermissibleStepAhead,
    bool CertifiedPortalTraversalValid = false,
    PositioningV4PortalTraversalState TraversalState = PositioningV4PortalTraversalState.PORTAL_APPROACH,
    double PortalPlaneSignedDistU = 0.0,
    double LateralPortalCoordU = 0.0);

public sealed record TopologicalRecoveryNodeResult(
    bool Valid,
    string NodeStrategy,
    float TargetX,
    float TargetY,
    float TargetZ,
    int TargetAreaId,
    bool BehindCompletedPortal);

/// <summary>
/// Fases G, H e I (2B.12-R2): Progressao topologica certificada por NavAreas[]/portais,
/// Corridor Steering com lookahead de curvas/degraus permissivos, e selecao ordenada de
/// nos de recovery topologico (somente no Positioning V4; zero alteracao no V3 ou NavMesh).
/// </summary>
public sealed class PositioningV4CorridorSteeringController
{
    public const double PortalArrivalRadius2D = 56.0;
    public const double PhaseEndArrivalRadius2D = 88.0;
    public const double AllowedVerticalDeltaU = 72.0;

    private readonly PositioningV4PhysicallyCertifiedPortalOverride? _portalOverride;
    private readonly PositioningV4CertifiedPortalTraversalController _portalTraversal;

    public PositioningV4CorridorSteeringController(
        PositioningV4PhysicallyCertifiedPortalOverride? portalOverride = null,
        PositioningV4CertifiedPortalTraversalController? portalTraversal = null)
    {
        _portalOverride = portalOverride;
        _portalTraversal = portalTraversal ?? new PositioningV4CertifiedPortalTraversalController();
    }

    public CorridorSteeringStepResult EvaluateStep(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        float botX, float botY, float botZ,
        int currentNavAreaId)
    {
        var areas = phaseRoute.NavAreas;
        if (areas == null || areas.Length == 0)
        {
            return new(0, false, "EMPTY_NAV_AREAS", true, botX, botY, botZ, "NONE", null, null, 0.0, false);
        }

        // 1) Progressao topologica certificada via PositioningV4CertifiedPortalTraversalController (2B.12-R3)
        // Proibe avancar apenas por distance2D <= 56u atras do plano do portal e impede corte de quina!
        var trav = _portalTraversal.EvaluateTraversal(nav, phaseRoute, currentAreaIndex, botX, botY, botZ, currentNavAreaId);
        int idx = trav.NextAreaIndex;
        bool progressed = trav.PortalAdvanced;
        string progressReason = trav.AdvancementReason;

        // Checar destino final da fase
        int finalArea = areas[^1];
        float endX = botX, endY = botY, endZ = botZ;
        if (phaseRoute.Waypoints.Length > 0)
        {
            var lastWp = phaseRoute.Waypoints[^1];
            endX = lastWp.X; endY = lastWp.Y; endZ = lastWp.Z;
        }
        else if (nav.TryGetAreaView(finalArea, out var avEnd))
        {
            endX = avEnd.Cx; endY = avEnd.Cy; endZ = avEnd.Cz;
        }

        bool phaseReached = idx >= areas.Length - 1
            && (currentNavAreaId == finalArea
                || (Dist2D(botX, botY, endX, endY) <= PhaseEndArrivalRadius2D && Math.Abs(botZ - endZ) <= AllowedVerticalDeltaU));

        // 2) Corridor Steering (Fase H + Regra 5 2B.12-R3):
        // Durante PORTAL_APPROACH/ALIGNMENT/ENTRY usa SOMENTE o alvo local certificado do portal atual (zero corte de quina!).
        float steerX = endX, steerY = endY, steerZ = endZ;
        string portalLabel = $"AREA_{areas[idx]}";
        string? activeChoke = null;
        string? nextChoke = null;
        bool permissibleStep = trav.PermissibleStepAhead;

        if (idx < areas.Length - 1)
        {
            int a = areas[idx], b = areas[idx + 1];
            portalLabel = $"{a}->{b}";
            if (IsChokeEdge(a, b, out string fid)) activeChoke = fid;
            if (idx + 2 < areas.Length && IsChokeEdge(b, areas[idx + 2], out string nfid)) nextChoke = nfid;

            if (trav.UseCertifiedLocalPortalTargetOnly && idx == currentAreaIndex)
            {
                // Usa exatamente o alvo pull-through calculado pelo PositioningV4CertifiedPortalTraversalController
                steerX = trav.TargetX; steerY = trav.TargetY; steerZ = trav.TargetZ;
            }
            else if (nav.TryGetPortalMidpoint(a, b, out float px, out float py, out float pz))
            {
                steerX = px; steerY = py; steerZ = pz;
                permissibleStep = (pz - botZ) > 10.0f && (pz - botZ) <= 24.0f && activeChoke == null;

                // Somente apos PORTAL_EXIT_CONFIRMED (e fora de gargalo estreito) permite tangente suave para o proximo portal
                if (!trav.UseCertifiedLocalPortalTargetOnly && activeChoke == null && nextChoke == null
                    && idx + 2 < areas.Length
                    && nav.TryGetPortalMidpoint(b, areas[idx + 2], out float lpx, out float lpy, out float lpz))
                {
                    double dCurPortal = Dist2D(botX, botY, px, py);
                    if (dCurPortal < 72.0)
                    {
                        float alpha = (float)Math.Clamp(1.0 - (dCurPortal / 72.0), 0.0, 0.25);
                        steerX = px * (1.0f - alpha) + lpx * alpha;
                        steerY = py * (1.0f - alpha) + lpy * alpha;
                        steerZ = pz * (1.0f - alpha) + lpz * alpha;
                    }
                }
            }
            else if (nav.TryGetAreaView(b, out var avB))
            {
                steerX = avB.Cx; steerY = avB.Cy; steerZ = avB.Cz;
            }
        }

        // 3) Calcular distancia restante 2D ate o fim da fase (ou primeiro choke a frente)
        double remDist = Dist2D(botX, botY, steerX, steerY);
        float pxAcc = steerX, pyAcc = steerY;
        for (int k = idx + 1; k < areas.Length - 1; k++)
        {
            if (IsChokeEdge(areas[k], areas[k + 1], out _))
                break;
            if (nav.TryGetPortalMidpoint(areas[k], areas[k + 1], out float nx, out float ny, out _))
            {
                remDist += Dist2D(pxAcc, pyAcc, nx, ny);
                pxAcc = nx; pyAcc = ny;
            }
        }

        return new CorridorSteeringStepResult(
            NextAreaIndex: idx,
            TopologicalProgressMade: progressed,
            ProgressReason: progressReason,
            PhaseDestinationReached: phaseReached,
            SteerX: steerX,
            SteerY: steerY,
            SteerZ: steerZ,
            CurrentPortalLabel: portalLabel,
            ActiveChokeFrontierId: activeChoke,
            NextChokeFrontierId: nextChoke,
            RemainingDist2DToRiskU: remDist,
            PermissibleStepAhead: permissibleStep,
            CertifiedPortalTraversalValid: trav.CertifiedPortalConditionsValid && trav.State != PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED,
            TraversalState: trav.State,
            PortalPlaneSignedDistU: trav.PortalPlaneSignedDistU,
            LateralPortalCoordU: trav.LateralPortalCoordU);
    }

    /// <summary>
    /// Fase I (2B.12-R2): Selecao ordenada de no de recovery topologico (nunca atras de portal concluido,
    /// nunca fora do corredor certificado, nunca pulando checkpoint).
    /// </summary>
    public TopologicalRecoveryNodeResult SelectTopologicalRecoveryNode(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        int attemptIndex)
    {
        var areas = phaseRoute.NavAreas;
        if (areas == null || areas.Length == 0)
            return new(false, "EMPTY_ROUTE", 0, 0, 0, -1, false);

        int idx = Math.Clamp(currentAreaIndex, 0, areas.Length - 1);
        int curArea = areas[idx];

        // 1) Microdesvio lateral certificado em direcao ao portal seguinte (contorna caixas/pilares como Area 697 T-Spawn)
        // Priorizado tambem na 1a tentativa (MaxRecoveriesPerPhase = 1) fora de gargalo para nao voltar para tras da caixa!
        if (idx < areas.Length - 1 && nav.TryGetPortalMidpoint(curArea, areas[idx + 1], out float pmx, out float pmy, out float pmz))
        {
            if (nav.TryGetAreaView(curArea, out var avC))
            {
                double dx = pmx - avC.Cx, dy = pmy - avC.Cy;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1.0)
                {
                    double sign = (attemptIndex % 2 == 0) ? -1.0 : 1.0;
                    // Offset perpendicular de 40u para contornar obstaculo central (ex: caixa T-Spawn)
                    float lx = (float)(pmx - (dy / len) * 40.0 * sign);
                    float ly = (float)(pmy + (dx / len) * 40.0 * sign);
                    return new(true, "UNCROSSED_PORTAL_MIDPOINT", lx, ly, pmz, areas[idx + 1], BehindCompletedPortal: false);
                }
            }
            return new(true, "UNCROSSED_PORTAL_MIDPOINT", pmx, pmy, pmz, areas[idx + 1], BehindCompletedPortal: false);
        }

        // 2) Ponto central seguro da NavArea certificada atual (fallback quando ja esta na area final)
        if (attemptIndex <= 1 && nav.TryGetAreaView(curArea, out var avCur))
        {
            return new(true, "CURRENT_CORRIDOR_SAFE_CENTER", avCur.Cx, avCur.Cy, avCur.Cz, curArea, BehindCompletedPortal: false);
        }

        // 3) Lookahead no proximo corredor certificado
        if (idx + 2 < areas.Length && nav.TryGetAreaView(areas[idx + 1], out var avNext))
        {
            return new(true, "NEXT_CORRIDOR_LOOKAHEAD", avNext.Cx, avNext.Cy, avNext.Cz, areas[idx + 1], BehindCompletedPortal: false);
        }

        if (nav.TryGetAreaView(curArea, out var avFallback))
        {
            return new(true, "CURRENT_CORRIDOR_SAFE_CENTER", avFallback.Cx, avFallback.Cy, avFallback.Cz, curArea, BehindCompletedPortal: false);
        }

        return new(false, "NO_VALID_RECOVERY_NODE", 0, 0, 0, -1, false);
    }

    private bool IsChokeEdge(int fromArea, int toArea, out string frontierId)
    {
        if (_portalOverride != null)
            return _portalOverride.IsCertifiedForwardEdge(fromArea, toArea, out frontierId);
        frontierId = string.Empty;
        return false;
    }

    private static double Dist2D(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));
}
