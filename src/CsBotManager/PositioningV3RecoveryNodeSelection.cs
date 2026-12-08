using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

public sealed class RecoveryNodeCandidate
{
    public string Name { get; init; } = string.Empty;
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public int AreaId { get; init; }
    public int Ring { get; init; }
    public double PhysicalDistance { get; init; } = -1.0;
    public double NavDistanceToMainWaypoint { get; init; } = -1.0;
    public double ExpectedRecoveryNavDistance { get; init; } = -1.0;
    public double BaselineNavDistanceToMainWaypoint { get; init; } = -1.0;
    public double DetourRatio { get; init; } = -1.0;
    public bool BypassesBlockedEdge { get; init; }
    public bool ReusesBlockedSegment { get; init; }
    public bool Occupied { get; init; }
    public bool PreviouslyPassed { get; init; }
    public bool Accepted { get; init; }
    public string RejectionReason { get; init; } = string.Empty;
    public int Score { get; init; }
}

public sealed class RecoveryNodeSelectionResult
{
    public bool HasUsefulNode { get; init; }
    public bool RecoveryRequired { get; init; } = true;
    public RecoveryNodeCandidate? Selected { get; init; }
    public IReadOnlyList<RecoveryNodeCandidate> Candidates { get; init; } = Array.Empty<RecoveryNodeCandidate>();
    public IReadOnlyList<RecoveryNodeCandidate> Rejected { get; init; } = Array.Empty<RecoveryNodeCandidate>();
    public int RejectedCoincident { get; init; }
    public int RejectedTooClose { get; init; }
    public int RejectedTooFar { get; init; }
    public int RejectedReuseBlockedEdge { get; init; }
    public int RejectedNoPath { get; init; }
    public int RejectedDetour { get; init; }
    public int RejectedOccupied { get; init; }
    public string DecisionCode { get; init; } = string.Empty;
    public int BlockedEdgeFromArea { get; init; }
    public int BlockedEdgeToArea { get; init; }
}

/// <summary>
/// Seletor pre-registrado de recovery node util (Marco 2B.10.17.4 §C).
/// Nunca seleciona "o proximo centroide NavMesh" cegamente; exige bypass geometrico do edge bloqueado.
/// </summary>
public static class PositioningV3RecoveryNodeSelector
{
    public const double RecoveryNodeArrivalRadiusUnits = 36.0;
    public const double MinPhysicalDistanceUnits = 48.0;
    public const double MaxPhysicalDistanceUnits = 600.0;
    public const double MaxDetourRatio = 1.20;
    public const int MaxRingDepth = 3;
    public const double QuantizedPositionUnits = 8.0;
    public const string NoUsefulNodeCode = "NO_USEFUL_RECOVERY_NODE";

    public static RecoveryNodeSelectionResult SelectRecoveryNode(
        float posX, float posY, float posZ,
        RouteWaypoint mainWaypoint,
        int blockedEdgeFromArea, int blockedEdgeToArea,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas = null,
        IReadOnlySet<int>? occupiedAreas = null,
        IReadOnlySet<int>? previouslyPassedAreas = null)
    {
        if (navMesh == null || mainWaypoint == null)
        {
            return new RecoveryNodeSelectionResult
            {
                HasUsefulNode = false,
                DecisionCode = "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                BlockedEdgeFromArea = blockedEdgeFromArea,
                BlockedEdgeToArea = blockedEdgeToArea,
            };
        }

        var pPos = navMesh.ProjectPoint(posX, posY, posZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pMain = navMesh.ProjectPoint(mainWaypoint.X, mainWaypoint.Y, mainWaypoint.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (pPos.AreaId <= 0 || pMain.AreaId <= 0)
        {
            return new RecoveryNodeSelectionResult
            {
                HasUsefulNode = false,
                DecisionCode = "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                BlockedEdgeFromArea = blockedEdgeFromArea,
                BlockedEdgeToArea = blockedEdgeToArea,
            };
        }

        // Baseline e distancias neurais sao calculadas no MESMO grafo efetivo usado pela rota
        // candidata: arestas comprovadamente falsas (1787<->1786) ficam fora do A*.
        var invalidEdges = PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges;
        var (baselineConnected, baselineLength, _) = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            navMesh, pPos.AreaId, pMain.AreaId, forbiddenAreas, invalidEdges);
        double baselineNav = baselineConnected && double.IsFinite(baselineLength) ? baselineLength : -1.0;

        var candidateAreas = CollectCandidateAreas(
            navMesh, pPos.AreaId, pMain.AreaId, blockedEdgeFromArea, blockedEdgeToArea, forbiddenAreas);

        var candidates = new List<RecoveryNodeCandidate>();
        int coincident = 0, tooClose = 0, tooFar = 0, reuse = 0, noPath = 0, detour = 0, occupiedCount = 0;

        foreach (var (areaId, ring) in candidateAreas)
        {
            if (!navMesh.TryGetAreaView(areaId, out var view))
            {
                continue;
            }

            double phys = Dist3(posX, posY, posZ, view.Cx, view.Cy, view.Cz);
            var (connectedToMain, pathLengthToMain, pathFromCandidate) =
                PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                    navMesh, areaId, pMain.AreaId, forbiddenAreas, invalidEdges);
            double? navToMain = connectedToMain && double.IsFinite(pathLengthToMain) ? pathLengthToMain : null;

            bool occupied = occupiedAreas != null && occupiedAreas.Contains(areaId);
            bool previouslyPassed = previouslyPassedAreas != null && previouslyPassedAreas.Contains(areaId);

            // "Reusa o segmento bloqueado" = o caminho do candidato ate o waypoint principal
            // atravessa a aresta bloqueada em QUALQUER posicao (nao apenas no primeiro passo).
            bool reusesBlocked = connectedToMain
                && blockedEdgeFromArea > 0 && blockedEdgeToArea > 0
                && ContainsDirectedEdge(pathFromCandidate, blockedEdgeFromArea, blockedEdgeToArea);

            // Quantizacao: mesma celula da posicao atual => coincidente.
            bool quantizedCoincident =
                Math.Abs(Quantize(view.Cx) - Quantize(posX)) <= QuantizedPositionUnits &&
                Math.Abs(Quantize(view.Cy) - Quantize(posY)) <= QuantizedPositionUnits &&
                Math.Abs(Quantize(view.Cz) - Quantize(posZ)) <= QuantizedPositionUnits;

            bool sameAreaAsBot = areaId == pPos.AreaId;

            double expected = phys >= 0 && navToMain.HasValue && navToMain.Value >= 0
                ? phys + navToMain.Value
                : -1.0;
            double ratio = expected > 0 && baselineNav > 1e-3 ? expected / baselineNav : -1.0;

            string reason = string.Empty;
            if (quantizedCoincident || sameAreaAsBot)
            {
                reason = "RECOVERY_NODE_COINCIDENT_WITH_CURRENT_POSITION";
                coincident++;
            }
            else if (phys < MinPhysicalDistanceUnits || phys <= RecoveryNodeArrivalRadiusUnits)
            {
                reason = "RECOVERY_NODE_TOO_CLOSE";
                tooClose++;
            }
            else if (phys > MaxPhysicalDistanceUnits)
            {
                reason = "RECOVERY_NODE_TOO_FAR";
                tooFar++;
            }
            else if (occupied)
            {
                reason = "RECOVERY_NODE_OCCUPIED";
                occupiedCount++;
            }
            else if (previouslyPassed)
            {
                reason = "RECOVERY_NODE_BEHIND_PASSED_PORTAL";
            }
            else if (!connectedToMain || !navToMain.HasValue || navToMain.Value < 0)
            {
                reason = "RECOVERY_NODE_NO_PATH_TO_MAIN_WAYPOINT";
                noPath++;
            }
            else if (reusesBlocked)
            {
                reason = "RECOVERY_NODE_REUSES_BLOCKED_SEGMENT";
                reuse++;
            }
            else if (ratio < 0 || ratio > MaxDetourRatio)
            {
                reason = "RECOVERY_NODE_EXCEEDS_DETOUR_RATIO";
                detour++;
            }

            bool accepted = string.IsNullOrEmpty(reason);
            int score = 0;
            if (accepted)
            {
                // Preferencia deterministica: menor detour, depois menor distancia fisica, depois maior anel (mais longe do edge bloqueado).
                score = (int)Math.Round(10000.0 - ratio * 1000.0 - phys);
            }

            candidates.Add(new RecoveryNodeCandidate
            {
                Name = $"navnode_{areaId}",
                X = view.Cx,
                Y = view.Cy,
                Z = view.Cz,
                AreaId = areaId,
                Ring = ring,
                PhysicalDistance = Math.Round(phys, 3),
                NavDistanceToMainWaypoint = navToMain.HasValue ? Math.Round(navToMain.Value, 3) : -1.0,
                ExpectedRecoveryNavDistance = Math.Round(expected, 3),
                BaselineNavDistanceToMainWaypoint = Math.Round(baselineNav, 3),
                DetourRatio = Math.Round(ratio, 4),
                BypassesBlockedEdge = !reusesBlocked && connectedToMain,
                ReusesBlockedSegment = reusesBlocked,
                Occupied = occupied,
                PreviouslyPassed = previouslyPassed,
                Accepted = accepted,
                RejectionReason = reason,
                Score = score,
            });
        }

        var acceptedList = candidates.Where(c => c.Accepted).OrderByDescending(c => c.Score).ToList();
        var selected = acceptedList.Count > 0 ? acceptedList[0] : null;
        var rejected = candidates.Where(c => !c.Accepted).ToList();

        return new RecoveryNodeSelectionResult
        {
            HasUsefulNode = selected != null,
            RecoveryRequired = true,
            Selected = selected,
            Candidates = candidates,
            Rejected = rejected,
            RejectedCoincident = coincident,
            RejectedTooClose = tooClose,
            RejectedTooFar = tooFar,
            RejectedReuseBlockedEdge = reuse,
            RejectedNoPath = noPath,
            RejectedDetour = detour,
            RejectedOccupied = occupiedCount,
            DecisionCode = selected != null ? "USEFUL_RECOVERY_NODE_SELECTED" : NoUsefulNodeCode,
            BlockedEdgeFromArea = blockedEdgeFromArea,
            BlockedEdgeToArea = blockedEdgeToArea,
        };
    }

    private static List<(int AreaId, int Ring)> CollectCandidateAreas(
        NavMeshGraph navMesh,
        int currentArea,
        int mainWaypointArea,
        int blockedFrom,
        int blockedTo,
        IReadOnlySet<int>? forbiddenAreas)
    {
        var ordered = new List<(int, int)>();
        var seen = new HashSet<int> { currentArea };

        // Anel 1..N por adjacency real (conn), pulando exclusivamente o edge bloqueado.
        var frontier = new List<int> { currentArea };
        for (int ring = 1; ring <= MaxRingDepth && frontier.Count > 0; ring++)
        {
            var next = new List<int>();
            foreach (int areaId in frontier)
            {
                if (!navMesh.TryGetAreaView(areaId, out var view))
                {
                    continue;
                }
                foreach (int nb in view.Connections)
                {
                    if (forbiddenAreas != null && forbiddenAreas.Contains(nb))
                    {
                        continue;
                    }
                    if (areaId == blockedFrom && nb == blockedTo)
                    {
                        continue; // nunca oferece o edge bloqueado como primeiro passo
                    }
                    if (!navMesh.IsTraversableDirectedEdge(areaId, nb))
                    {
                        continue;
                    }
                    if (seen.Add(nb))
                    {
                        ordered.Add((nb, ring));
                        next.Add(nb);
                    }
                }
            }
            frontier = next;
        }

        // Caminho alternativo ate o waypoint principal sem cruzar o edge bloqueado.
        var forbiddenWithBlock = new HashSet<int>(forbiddenAreas ?? new HashSet<int>());
        if (blockedTo > 0)
        {
            forbiddenWithBlock.Add(blockedTo);
        }
        var (altConnected, _, altPath) = navMesh.FindShortestAreaPath(
            currentArea, mainWaypointArea, forbiddenWithBlock, double.PositiveInfinity);
        if (altConnected && altPath.Length >= 2)
        {
            for (int i = 1; i < Math.Min(altPath.Length, 6); i++)
            {
                if (seen.Add(altPath[i]))
                {
                    ordered.Add((altPath[i], 0));
                }
            }
        }

        return ordered;
    }

    private static double Quantize(float value) => Math.Round(value / QuantizedPositionUnits) * QuantizedPositionUnits;

    private static bool ContainsDirectedEdge(int[] path, int from, int to)
    {
        if (path == null || path.Length < 2)
        {
            return false;
        }
        for (int i = 1; i < path.Length; i++)
        {
            if (path[i - 1] == from && path[i] == to)
            {
                return true;
            }
        }
        return false;
    }

    private static double Dist3(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}