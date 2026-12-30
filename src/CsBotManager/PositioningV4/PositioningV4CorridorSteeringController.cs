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
    double LateralPortalCoordU = 0.0,
    string PortalDigest = "",
    bool OffRouteOvershootRejoin = false);

public sealed record TopologicalRecoveryNodeResult(
    bool Valid,
    string NodeStrategy,
    float TargetX,
    float TargetY,
    float TargetZ,
    int TargetAreaId,
    bool BehindCompletedPortal,
    string RejectionSummary = "");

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
    public const double MinRecoverySeparationFromBotUnits = 28.0;
    public const double MinBlockerClearanceUnits = 38.0;
    public const double MinBlockerEndpointRejectUnits = 34.0;
    public const double MinBlockerSegmentRejectUnits = 26.0;
    public const double MinBlockerSegmentClearUnits = 30.0;
    public const double HullHalfWidthUnits = 14.0;

    private static readonly double[] TanOffsets = { 44.0, 60.0, 32.0 };
    private static readonly double[] FwdShiftsBlocker = { 16.0, 28.0, 0.0, -14.0 };
    private static readonly double[] FwdShiftsNoBlocker = { 0.0, 12.0, -14.0 };
    private static readonly double[] FwdShiftsSubProbe = { -28.0, -14.0, 0.0, 12.0 };
    private static readonly double[] RetreatDistances = { 38.0, 28.0 };
    private static readonly double[] PortalOffsets = { 40.0, 24.0 };
    private static readonly double[] EscapeAnglesDeg = { 90.0, -90.0, 135.0, -135.0, 45.0, -45.0, 180.0 };
    private static readonly double[] EscapeDistances = { 42.0, 56.0, 32.0 };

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
            return new(0, false, "EMPTY_NAV_AREAS", true, botX, botY, botZ, "NONE", null, null, 0.0, false);
        }

        // 1) Progressao topologica certificada via PositioningV4CertifiedPortalTraversalController (2B.12-R3)
        // Proibe avancar apenas por distance2D <= 56u atras do plano do portal e impede corte de quina!
        var trav = _portalTraversal.EvaluateTraversal(
            nav, phaseRoute, currentAreaIndex, botX, botY, botZ, currentNavAreaId,
            postRecoveryMemory, currentTick, tryTraceWall, tryTraceNavHull, recentObstacleMemory,
            botVelZ: botVelZ);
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
            LateralPortalCoordU: trav.LateralPortalCoordU,
            PortalDigest: trav.PortalDigest,
            OffRouteOvershootRejoin: trav.OffRouteOvershootRejoin);
    }

    /// <summary>
    /// Fase I (2B.12-R2): Selecao ordenada de no de recovery topologico (nunca atras de portal concluido,
    /// nunca fora do corredor certificado, nunca pulando checkpoint).
    /// </summary>
    public TopologicalRecoveryNodeResult SelectTopologicalRecoveryNode(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        int attemptIndex) =>
        SelectTopologicalRecoveryNode(
            nav, phaseRoute, currentAreaIndex, attemptIndex,
            botX: float.NaN, botY: float.NaN, botZ: float.NaN,
            tryTraceWall: null,
            blockerX: float.NaN, blockerY: float.NaN);

    /// <summary>
    /// MOV-01 (Onda 4.3 + Onda 4.4): Sobrecarga com posicao real do bot, checagem opcional de parede solida
    /// e posicao opcional do aliado bloqueador (para contornar hits de player e quinas nao vistas por raio fino).
    /// Sempre preserva areas[idx..idx+2] e BehindCompletedPortal=false.
    /// </summary>
    public TopologicalRecoveryNodeResult SelectTopologicalRecoveryNode(
        NavMeshGraph nav,
        PositioningV4PhaseRoute phaseRoute,
        int currentAreaIndex,
        int attemptIndex,
        float botX,
        float botY,
        float botZ,
        Func<float, float, float, float, float, float, bool?>? tryTraceWall,
        float blockerX = float.NaN,
        float blockerY = float.NaN,
        int subProbe = 0,
        double failedDirX = double.NaN,
        double failedDirY = double.NaN,
        double avoidDirX2 = double.NaN,
        double avoidDirY2 = double.NaN,
        Func<float, float, float, float, float, float, bool?>? tryTraceNavHull = null)
    {
        var areas = phaseRoute.NavAreas;
        if (areas == null || areas.Length == 0)
            return new(false, "EMPTY_ROUTE", 0, 0, 0, -1, false);

        int idx = Math.Clamp(currentAreaIndex, 0, areas.Length - 1);
        int curArea = areas[idx];
        bool hasBotPos = !float.IsNaN(botX) && !float.IsNaN(botY) && !float.IsNaN(botZ);
        bool hasBlocker = hasBotPos && !float.IsNaN(blockerX) && !float.IsNaN(blockerY);
        bool hasFailedDir = !double.IsNaN(failedDirX) && !double.IsNaN(failedDirY);
        bool hasAvoidDir2 = !double.IsNaN(avoidDirX2) && !double.IsNaN(avoidDirY2);
        float? floorRefZ = null;
        int rejWall = 0, rejHull = 0, rejBlocker = 0, rejNav = 0, rejDiverse = 0;

        string BuildRejectSummary() => $"wall={rejWall},hull={rejHull},blocker={rejBlocker},nav={rejNav},diverse={rejDiverse}";

        bool IsSegmentClear(float ax, float ay, float az, float bx, float by, float bz)
        {
            if (tryTraceWall == null) return true;
            // Fail-closed: quando ha raytrace configurado, exige confirmacao explicita (== false).
            // Se o bot estiver anormalmente acima do piso da area atual (ex.: sobre batente/bloqueador),
            // reduz altura do raio para nao acertar a verga/teto, sem nunca descer abaixo dos pes (az + 4.0f).
            float traceAz = (floorRefZ.HasValue && az > floorRefZ.Value + 20.0f)
                ? Math.Max(az + 4.0f, Math.Min(az + 12.0f, floorRefZ.Value + 32.0f))
                : (az + 24.0f);
            float dzSeg = bz - az;
            if (dzSeg > 6.5f)
            {
                traceAz = MathF.Max(traceAz, MathF.Max(az + 19.0f, bz + 4.0f));
                return tryTraceWall(ax, ay, traceAz, bx, by, bz + 24.0f) == false;
            }
            if (tryTraceWall(ax, ay, traceAz, bx, by, bz + 24.0f) != false)
                return false;
            // Estritamente acima de sv_stepsize=18u (zero falso positivo em degraus/meios-fios <=18u),
            // plano em az+19u para detectar obstaculos de 19..23u mesmo com offset NavMesh +3.5..+5.7u.
            if (MathF.Abs(dzSeg) <= 6.5f)
                return tryTraceWall(ax, ay, az + 19.0f, bx, by, az + 19.0f) == false;
            return true;
        }

        // MOV-RC3 + M4 (Causa 1B W44_PORTAL_743_783): quando tryTraceNavHull esta disponivel, valida volume 3D
        // como preferencia forte em IsHullSegmentClear sem gerar hard-reject em corredores estreitos (<29u) livres no eixo central.
        bool IsHullSegmentClear(float ax, float ay, float az, float bx, float by, float bz)
        {
            if (tryTraceNavHull != null)
                return tryTraceNavHull(ax, ay, az, bx, by, bz) == false;
            if (tryTraceWall == null) return true;
            double dx = bx - ax, dy = by - ay;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= 1e-3) return true;
            float px = (float)(-dy / len * HullHalfWidthUnits);
            float py = (float)(dx / len * HullHalfWidthUnits);
            return IsSegmentClear(ax + px, ay + py, az, bx + px, by + py, bz)
                && IsSegmentClear(ax - px, ay - py, az, bx - px, by - py, bz);
        }

        bool IsDiverseFromFailed(float cx, float cy)
        {
            if ((!hasFailedDir && !hasAvoidDir2) || !hasBotPos) return true;
            double dx = cx - botX, dy = cy - botY;
            double dlen = Math.Sqrt(dx * dx + dy * dy);
            if (dlen <= 1e-3) return false;
            double nx = dx / dlen, ny = dy / dlen;
            if (hasFailedDir && (nx * failedDirX + ny * failedDirY) >= 0.35) return false;
            if (hasAvoidDir2 && (nx * avoidDirX2 + ny * avoidDirY2) >= 0.35) return false;
            return true;
        }

        bool IsBlockerPathAllowed(float cx, float cy, out bool isFullyClear)
        {
            isFullyClear = true;
            if (!hasBlocker) return true;
            double curBlkDist = Dist2D(botX, botY, blockerX, blockerY);
            double dBlk = Dist2D(cx, cy, blockerX, blockerY);
            if (curBlkDist < MinBlockerSegmentRejectUnits)
            {
                // Bots ja colados (< 26u): permite exclusivamente vetores que se afastam do bloqueador.
                double dxCand = cx - botX, dyCand = cy - botY;
                double dxBlk = blockerX - botX, dyBlk = blockerY - botY;
                double dot = dxCand * dxBlk + dyCand * dyBlk;
                if (dot > 0.0 || dBlk <= curBlkDist + 4.0)
                {
                    isFullyClear = false;
                    return false;
                }
                isFullyClear = dBlk >= MinBlockerClearanceUnits;
                return true;
            }
            double dSeg = PointToSegmentDistance2D(blockerX, blockerY, botX, botY, cx, cy);
            if (dBlk < MinBlockerEndpointRejectUnits || dSeg < MinBlockerSegmentRejectUnits)
            {
                isFullyClear = false;
                return false;
            }
            isFullyClear = dBlk >= MinBlockerClearanceUnits && dSeg >= MinBlockerSegmentClearUnits;
            return true;
        }

        if (idx < areas.Length - 1 && nav.TryGetPortalMidpoint(curArea, areas[idx + 1], out float pmx, out float pmy, out float pmz))
        {
            int nextArea = areas[idx + 1];
            bool hasCurView = nav.TryGetAreaView(curArea, out var avC);
            if (hasCurView) floorRefZ = avC.Cz;
            bool hasNextView = nav.TryGetAreaView(nextArea, out var avN);
            int maxAllowedLook = Math.Min(areas.Length - 1, idx + 2);

            bool IsValidCorridorRecoveryPoint(float cx, float cy, float cz, double fwdX, double fwdY, bool checkFwd, out float outZ, out int outAreaId)
            {
                outZ = cz;
                outAreaId = -1;
                if (checkFwd && hasCurView && ((cx - avC.Cx) * fwdX + (cy - avC.Cy) * fwdY) < -4.0)
                    return false;
                var proj = nav.ProjectPoint(cx, cy, cz, 32.0f);
                if (!proj.IsValid) return false;
                for (int k = idx; k <= maxAllowedLook; k++)
                {
                    if (proj.AreaId == areas[k])
                    {
                        outZ = proj.ProjectedZ;
                        outAreaId = proj.AreaId;
                        return true;
                    }
                }
                return false;
            }

            if (hasCurView)
            {
                double refDx = hasNextView ? (avN.Cx - avC.Cx) : (pmx - avC.Cx);
                double refDy = hasNextView ? (avN.Cy - avC.Cy) : (pmy - avC.Cy);
                double len = Math.Sqrt(refDx * refDx + refDy * refDy);
                if (len > 1.0)
                {
                    double fx = refDx / len;
                    double fy = refDy / len;
                    double prefSign = ((attemptIndex + subProbe) % 2 == 0) ? -1.0 : 1.0;
                    Span<double> signs = stackalloc double[2] { prefSign, -prefSign };

                    // Sub-probe >= 2 (Onda 4.4): prioriza recuo seguro de desengate dentro do corredor certificado
                    // quando a tangente inicial e a oposta falharam fisicamente dentro da mesma janela de 48 ticks.
                    if (hasBotPos && subProbe >= 2)
                    {
                        if (Dist2D(avC.Cx, avC.Cy, botX, botY) >= 18.0
                            && IsBlockerPathAllowed(avC.Cx, avC.Cy, out _)
                            && IsSegmentClear(botX, botY, botZ, avC.Cx, avC.Cy, avC.Cz)
                            && IsDiverseFromFailed(avC.Cx, avC.Cy))
                        {
                            return new(true, "CURRENT_CORRIDOR_SAFE_CENTER", avC.Cx, avC.Cy, avC.Cz, curArea, BehindCompletedPortal: false);
                        }

                        for (int ri = 0; ri < RetreatDistances.Length; ri++)
                        {
                            double rd = RetreatDistances[ri];
                            float rcx = (float)(botX - fx * rd);
                            float rcy = (float)(botY - fy * rd);
                            if (Dist2D(rcx, rcy, botX, botY) < 18.0)
                                continue;
                            if (!IsBlockerPathAllowed(rcx, rcy, out _))
                                continue;
                            if (!IsValidCorridorRecoveryPoint(rcx, rcy, botZ, fx, fy, checkFwd: false, out float rProjZ, out int rAreaId))
                                continue;
                            if (!IsSegmentClear(botX, botY, botZ, rcx, rcy, rProjZ))
                                continue;
                            if (!IsDiverseFromFailed(rcx, rcy))
                                continue;
                            return new(true, "TANGENTIAL_OBSTACLE_BYPASS", rcx, rcy, rProjZ, rAreaId, BehindCompletedPortal: false);
                        }
                    }

                    // Passo 0 (MOV-01 Onda 4.4): Sempre que hasBotPos == true, gera bypass tangencial real
                    // a partir da posicao travada (cobre quinas nao vistas por raio fino e bloqueios por aliados).
                    if (hasBotPos)
                    {
                        double[] fwdShifts = subProbe > 0
                            ? FwdShiftsSubProbe
                            : (hasBlocker ? FwdShiftsBlocker : FwdShiftsNoBlocker);

                        bool foundTan = false;
                        bool bestDiverse = false;
                        bool bestBlockerClear = false;
                        bool bestHullClear = false;
                        bool bestClearToPortal = false;
                        double bestScore = double.MaxValue;
                        float bestTx = 0f, bestTy = 0f, bestTz = botZ;
                        int bestAreaId = nextArea;

                        for (int oi = 0; oi < TanOffsets.Length; oi++)
                        {
                            double offset = TanOffsets[oi];
                            for (int fi = 0; fi < fwdShifts.Length; fi++)
                            {
                                double fShift = fwdShifts[fi];
                                for (int si = 0; si < signs.Length; si++)
                                {
                                    double sign = signs[si];
                                    float cx = (float)(botX - fy * offset * sign + fx * fShift);
                                    float cy = (float)(botY + fx * offset * sign + fy * fShift);
                                    if (Dist2D(cx, cy, botX, botY) < MinRecoverySeparationFromBotUnits)
                                        continue;
                                    bool isDiverse = IsDiverseFromFailed(cx, cy);
                                    if (subProbe >= 1 && !isDiverse)
                                    { rejDiverse++; continue; }
                                    if (subProbe == 0 && hasFailedDir && !isDiverse)
                                    {
                                        rejDiverse++;
                                        if (foundTan && bestDiverse) continue;
                                    }
                                    if (!IsBlockerPathAllowed(cx, cy, out bool blockerClear))
                                    { rejBlocker++; continue; }
                                    if (foundTan && !blockerClear && bestBlockerClear && (isDiverse == bestDiverse || !hasFailedDir))
                                        continue;
                                    if (!IsValidCorridorRecoveryPoint(cx, cy, botZ, fx, fy, checkFwd: false, out float projZ, out int candAreaId))
                                    { rejNav++; continue; }
                                    if (!IsSegmentClear(botX, botY, botZ, cx, cy, projZ))
                                    { rejWall++; continue; }

                                    bool hullClear = IsHullSegmentClear(botX, botY, botZ, cx, cy, projZ);
                                    if (!hullClear) rejHull++;

                                    bool clearToPortal = IsSegmentClear(cx, cy, projZ, pmx, pmy, pmz)
                                        || (hasNextView && IsSegmentClear(cx, cy, projZ, avN.Cx, avN.Cy, avN.Cz));
                                    double dGoal = hasNextView
                                        ? Dist2D(cx, cy, avN.Cx, avN.Cy)
                                        : Dist2D(cx, cy, pmx, pmy);

                                    bool better = !foundTan
                                        || (hasFailedDir && isDiverse && !bestDiverse)
                                        || ((!hasFailedDir || isDiverse == bestDiverse) && (
                                            (blockerClear && !bestBlockerClear)
                                            || (blockerClear == bestBlockerClear && clearToPortal && !bestClearToPortal)
                                            || (blockerClear == bestBlockerClear && clearToPortal == bestClearToPortal && hullClear && !bestHullClear)
                                            || (blockerClear == bestBlockerClear && clearToPortal == bestClearToPortal && hullClear == bestHullClear && dGoal < bestScore)));
                                    if (better)
                                    {
                                        foundTan = true;
                                        bestDiverse = isDiverse;
                                        bestBlockerClear = blockerClear;
                                        bestHullClear = hullClear;
                                        bestClearToPortal = clearToPortal;
                                        bestScore = dGoal;
                                        bestTx = cx;
                                        bestTy = cy;
                                        bestTz = projZ;
                                        bestAreaId = candAreaId;
                                    }
                                }
                            }
                        }

                        if (foundTan)
                        {
                            return new(true, "TANGENTIAL_OBSTACLE_BYPASS", bestTx, bestTy, bestTz, bestAreaId, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                        }
                    }

                    // Passo 1: Microdesvio lateral certificado em direcao ao portal seguinte (exige linha livre, separacao minima e folga de bloqueador).
                    float bestX = 0f, bestY = 0f, bestZ = pmz;
                    int bestP1AreaId = nextArea;
                    double bestDistToNext = double.MaxValue;
                    bool bestP1HullClear = false;
                    bool bestP1Diverse = false;
                    bool foundValid = false;

                    for (int oi = 0; oi < PortalOffsets.Length; oi++)
                    {
                        double offset = PortalOffsets[oi];
                        for (int si = 0; si < signs.Length; si++)
                        {
                            double sign = signs[si];
                            float cx = (float)(pmx - fy * offset * sign);
                            float cy = (float)(pmy + fx * offset * sign);
                            if (hasBotPos && Dist2D(cx, cy, botX, botY) < MinRecoverySeparationFromBotUnits)
                                continue;
                            bool p1Diverse = IsDiverseFromFailed(cx, cy);
                            if (subProbe > 0 && !p1Diverse)
                            { rejDiverse++; continue; }
                            if (subProbe == 0 && hasFailedDir && !p1Diverse)
                            {
                                rejDiverse++;
                                if (foundValid && bestP1Diverse) continue;
                            }
                            if (!IsBlockerPathAllowed(cx, cy, out _))
                            { rejBlocker++; continue; }
                            if (IsValidCorridorRecoveryPoint(cx, cy, pmz, fx, fy, checkFwd: true, out float projZ, out int candAreaId))
                            {
                                if (hasBotPos && !IsSegmentClear(botX, botY, botZ, cx, cy, projZ))
                                { rejWall++; continue; }
                                bool hullClear = !hasBotPos || IsHullSegmentClear(botX, botY, botZ, cx, cy, projZ);
                                if (!hullClear) rejHull++;
                                double dNext = hasNextView
                                    ? Dist2D(cx, cy, avN.Cx, avN.Cy)
                                    : Math.Abs(offset);
                                bool p1Better = !foundValid
                                    || (hasFailedDir && p1Diverse && !bestP1Diverse)
                                    || ((!hasFailedDir || p1Diverse == bestP1Diverse) && (
                                        (hullClear && !bestP1HullClear)
                                        || (hullClear == bestP1HullClear && dNext < bestDistToNext)));
                                if (p1Better)
                                {
                                    foundValid = true;
                                    bestP1Diverse = p1Diverse;
                                    bestP1HullClear = hullClear;
                                    bestDistToNext = dNext;
                                    bestX = cx;
                                    bestY = cy;
                                    bestZ = projZ;
                                    bestP1AreaId = candAreaId;
                                }
                            }
                            else
                            {
                                rejNav++;
                            }
                        }
                        if (foundValid && bestP1HullClear && (!hasFailedDir || bestP1Diverse)) break;
                    }

                    if (foundValid)
                    {
                        return new(true, "UNCROSSED_PORTAL_MIDPOINT", bestX, bestY, bestZ, bestP1AreaId, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                    }

                    // Passo 2 (MOV-01): Recuo ao centro seguro da area certificada atual quando suficientemente afastado e livre.
                    // Em P0 com failedDir, prefere candidato diverso; se nenhum outro existir, aceita centro seguro livre.
                    bool curCenterOk = (!hasBotPos || Dist2D(avC.Cx, avC.Cy, botX, botY) >= 20.0)
                        && (subProbe == 0 || IsDiverseFromFailed(avC.Cx, avC.Cy))
                        && IsBlockerPathAllowed(avC.Cx, avC.Cy, out _)
                        && (!hasBotPos || IsSegmentClear(botX, botY, botZ, avC.Cx, avC.Cy, avC.Cz));
                    if (curCenterOk && (!hasFailedDir || IsDiverseFromFailed(avC.Cx, avC.Cy)))
                    {
                        return new(true, "CURRENT_CORRIDOR_SAFE_CENTER", avC.Cx, avC.Cy, avC.Cz, curArea, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                    }

                    if ((!hasBotPos || Dist2D(pmx, pmy, botX, botY) >= MinRecoverySeparationFromBotUnits)
                        && (subProbe == 0 || IsDiverseFromFailed(pmx, pmy))
                        && IsBlockerPathAllowed(pmx, pmy, out _)
                        && IsValidCorridorRecoveryPoint(pmx, pmy, pmz, fx, fy, checkFwd: true, out float midProjZ, out int midAreaId)
                        && (!hasBotPos || IsSegmentClear(botX, botY, botZ, pmx, pmy, midProjZ))
                        && (!hasFailedDir || IsDiverseFromFailed(pmx, pmy)))
                    {
                        return new(true, "UNCROSSED_PORTAL_MIDPOINT", pmx, pmy, midProjZ, midAreaId, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                    }

                    if (hasNextView
                        && (subProbe == 0 || IsDiverseFromFailed(avN.Cx, avN.Cy))
                        && IsBlockerPathAllowed(avN.Cx, avN.Cy, out _)
                        && (!hasBotPos || IsSegmentClear(botX, botY, botZ, avN.Cx, avN.Cy, avN.Cz))
                        && (!hasFailedDir || IsDiverseFromFailed(avN.Cx, avN.Cy)))
                    {
                        return new(true, "NEXT_CORRIDOR_LOOKAHEAD", avN.Cx, avN.Cy, avN.Cz, nextArea, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                    }

                    if (curCenterOk)
                    {
                        return new(true, "CURRENT_CORRIDOR_SAFE_CENTER", avC.Cx, avC.Cy, avC.Cz, curArea, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                    }

                    // MOV-RC3 + P1 #7: Escape angular em corredor quando sanduichado por parede + aliado (somente subProbe >= 1,
                    // nunca cruzando portal/choke concluido: minEscapeLook = idx, exigindo hull clear preferencialmente e Status != ExplicitSpecialTransition).
                    if (hasBotPos && subProbe >= 1)
                    {
                        double baseDx = hasFailedDir ? failedDirX : fx;
                        double baseDy = hasFailedDir ? failedDirY : fy;
                        int minEscapeLook = idx;
                        bool foundEsc = false;
                        bool bestEscHull = false;
                        bool bestEscBlockerClear = false;
                        float bestEx = 0f, bestEy = 0f, bestEz = botZ;
                        int bestEA = -1;

                        for (int di = 0; di < EscapeDistances.Length; di++)
                        {
                            double dist = EscapeDistances[di];
                            for (int ai = 0; ai < EscapeAnglesDeg.Length; ai++)
                            {
                                double rad = EscapeAnglesDeg[ai] * (Math.PI / 180.0);
                                double cos = Math.Cos(rad), sin = Math.Sin(rad);
                                double edx = baseDx * cos - baseDy * sin;
                                double edy = baseDx * sin + baseDy * cos;
                                float ecx = (float)(botX + edx * dist);
                                float ecy = (float)(botY + edy * dist);
                                if (!IsDiverseFromFailed(ecx, ecy)) { rejDiverse++; continue; }

                                bool escBlockerClear = IsBlockerPathAllowed(ecx, ecy, out bool fullBlkClr) && fullBlkClr;
                                if (hasBlocker && !escBlockerClear)
                                {
                                    // Rejeita se aponta diretamente para o aliado bloqueador (< 26u ou dot > 0.35)
                                    double bdx = blockerX - botX, bdy = blockerY - botY;
                                    double blen = Math.Sqrt(bdx * bdx + bdy * bdy);
                                    if (blen > 1e-3 && (edx * (bdx / blen) + edy * (bdy / blen)) > 0.35)
                                    { rejBlocker++; continue; }
                                    if (PointToSegmentDistance2D(blockerX, blockerY, botX, botY, ecx, ecy) < MinBlockerSegmentRejectUnits)
                                    { rejBlocker++; continue; }
                                }
                                var eProj = nav.ProjectPoint(ecx, ecy, botZ, 32.0f);
                                if (!eProj.IsValid) { rejNav++; continue; }
                                bool inCorridor = false;
                                for (int k = minEscapeLook; k <= maxAllowedLook; k++)
                                {
                                    if (eProj.AreaId == areas[k]) { inCorridor = true; break; }
                                }
                                if (!inCorridor)
                                {
                                    // Permite vizinho caminhavel nao-choke adjacente a curArea (ex.: area aberta lateral a poligono triangular)
                                    var escEdge = nav.EvaluateDirectedEdgeTraversability(curArea, eProj.AreaId, allowExplicitSpecialTransition: false);
                                    double escPw = nav.GetPortalWidth(curArea, eProj.AreaId);
                                    bool isSafeAdjacent = eProj.AreaId != curArea
                                        && escEdge.Traversable
                                        && escEdge.Status != DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition
                                        && !IsChokeEdge(curArea, eProj.AreaId, out _)
                                        && (escPw < 0.0 || escPw >= PositioningV3SegmentCertifier.MinPortalWidthUnits);
                                    if (!isSafeAdjacent) { rejNav++; continue; }
                                }
                                if (!IsSegmentClear(botX, botY, botZ, ecx, ecy, eProj.ProjectedZ)) { rejWall++; continue; }
                                bool escHull = IsHullSegmentClear(botX, botY, botZ, ecx, ecy, eProj.ProjectedZ);
                                if (!escHull) rejHull++;

                                bool betterEsc = !foundEsc
                                    || (escBlockerClear && !bestEscBlockerClear)
                                    || (escBlockerClear == bestEscBlockerClear && escHull && !bestEscHull);
                                if (betterEsc)
                                {
                                    foundEsc = true;
                                    bestEscBlockerClear = escBlockerClear;
                                    bestEscHull = escHull;
                                    bestEx = ecx; bestEy = ecy; bestEz = eProj.ProjectedZ; bestEA = eProj.AreaId;
                                    if (bestEscBlockerClear && bestEscHull) break;
                                }
                            }
                            if (foundEsc && bestEscBlockerClear && bestEscHull) break;
                        }

                        if (foundEsc)
                        {
                            return new(true, "CORRIDOR_ANGULAR_ESCAPE", bestEx, bestEy, bestEz, bestEA, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
                        }
                    }

                    return new(false, "NO_VALID_RECOVERY_NODE", 0, 0, 0, -1, false, RejectionSummary: BuildRejectSummary());
                }
            }
            if ((!hasBotPos || IsSegmentClear(botX, botY, botZ, pmx, pmy, pmz)) && IsBlockerPathAllowed(pmx, pmy, out _))
                return new(true, "UNCROSSED_PORTAL_MIDPOINT", pmx, pmy, pmz, nextArea, BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
            return new(false, "NO_VALID_RECOVERY_NODE", 0, 0, 0, -1, false, RejectionSummary: BuildRejectSummary());
        }

        // MOV-RC2: Quando nao ha midpoint 2D (aresta disjunta como drop-down ou degrau vertical),
        // NUNCA seleciona um cliff ascendente (> +18u) como drop-down nem repete direcao que falhou.
        if (idx < areas.Length - 1 && nav.TryGetAreaView(areas[idx + 1], out var avDropNext))
        {
            bool notUpwardCliff = !hasBotPos || (avDropNext.Cz <= botZ + 18.0f);
            bool diverseOk = subProbe == 0 || IsDiverseFromFailed(avDropNext.Cx, avDropNext.Cy);
            bool clearOk = !hasBotPos || IsSegmentClear(botX, botY, botZ, avDropNext.Cx, avDropNext.Cy, avDropNext.Cz);
            if (notUpwardCliff && diverseOk && clearOk)
            {
                return new(true, "NEXT_CORRIDOR_LOOKAHEAD", avDropNext.Cx, avDropNext.Cy, avDropNext.Cz, areas[idx + 1], BehindCompletedPortal: false, RejectionSummary: BuildRejectSummary());
            }
            if (!notUpwardCliff) rejWall++;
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

    internal static double PointToSegmentDistance2D(double px, double py, double ax, double ay, double bx, double by)
    {
        double abx = bx - ax, aby = by - ay;
        double lenSq = abx * abx + aby * aby;
        if (lenSq <= 1e-6) return Dist2D(px, py, ax, ay);
        double t = Math.Clamp(((px - ax) * abx + (py - ay) * aby) / lenSq, 0.0, 1.0);
        return Dist2D(px, py, ax + abx * t, ay + aby * t);
    }
}
