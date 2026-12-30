using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager.Serialization;

namespace CsBotManager.PositioningV4;

public sealed record PositioningV4AuthorityEvent(
    string Stage,
    float ServerTime,
    int Tick,
    int RoundId,
    string Team,
    int BotSlot,
    string PlanId,
    bool Accepted,
    string Reason,
    string Controller,
    float? MovedUnits2D = null,
    string? TargetSpotId = null,
    string? MatchId = null,
    int AssignmentVersion = 0,
    string? CoveredSectorId = null,
    string? CancelReason = null,
    string? SuccessorPlanId = null,
    string? Role = null);

public sealed class PositioningV4BotMovementTrack
{
    public string MatchId { get; init; } = string.Empty;
    public int RoundId { get; init; }
    public string Team { get; init; } = string.Empty;
    public int BotSlot { get; init; }
    public string PlanId { get; init; } = string.Empty;
    public int AssignmentVersion { get; set; } = 1;
    public string Role { get; set; } = string.Empty;
    public string Controller { get; init; } = string.Empty;
    public string DestinationSpotId { get; set; } = string.Empty;
    public float? DestinationX { get; set; }
    public float? DestinationY { get; set; }
    public float? DestinationZ { get; set; }
    public string CoveredSectorId { get; set; } = string.Empty;
    public float StartX { get; init; }
    public float StartY { get; init; }
    public float MaxMovedUnits2D { get; set; }
    public float? MinDistToDestination2D { get; set; }
    public int OrdersPublishedCount { get; set; }
    public int OrdersConsumedCount { get; set; }
    public int OrderTick { get; init; }
    public int? MovementStartTick { get; set; }
    public int? ArrivalTick { get; set; }
    public float? StartedAt { get; set; }
    public float? MovementStartedAt { get; set; }
    public float? SpawnExitTimeS { get; set; }
    public float? ProgressingAt { get; set; }
    public float? ArrivedAt { get; set; }
    public float? FacingSectorAt { get; set; }
    public float? FacingStartedAt { get; set; }
    public float? HeldUntil { get; set; }
    public float DistanceTraveled2D { get; set; }
    public float IdleTimeS { get; set; }
    public float HoldTimeS { get; set; }
    public string TacticName { get; set; } = string.Empty;
    public float? LastYawErrorDeg { get; set; }
    public string TerminalStage { get; set; } = "Started";
    public string CancelReason { get; set; } = string.Empty;
    public string SuccessorPlanId { get; set; } = string.Empty;
    public bool MovementEventRecorded { get; set; }
    public bool MovementStartRecorded { get; set; }
    public bool ProgressingRecorded { get; set; }
    public bool ArrivedRecorded { get; set; }
    public bool FacingSectorRecorded { get; set; }
    public bool HeldRecorded { get; set; }
    public bool TerminalRecorded { get; set; }
    public double CumulativeNavProgressUnits { get; set; }
    public string LastNavProgressClassification { get; set; } = string.Empty;
    public double? LastRemainingNavDistanceUnits { get; set; }
    internal float LastObsX { get; set; }
    internal float LastObsY { get; set; }
    internal float LastObsTime { get; set; }
    internal bool HasLastObs { get; set; }
}

/// <summary>
/// Auditoria causal da cadeia de autoridade do PositioningV4:
/// PlanningRequested -> CandidateGenerated -> PlanValidated -> PlanCommitted -> OrdersPublished -> OrdersConsumed -> MovementObserved
/// e ciclo físico R01: Started -> Progressing -> Arrived -> FacingSector -> Held (ou saída terminal justificada).
/// Não substitui nem altera os controladores ou contratos existentes do PositioningV4.
/// </summary>
public sealed class PositioningV4AuthorityAuditLogger
{
    private readonly object _gate = new();
    private readonly List<PositioningV4AuthorityEvent> _events = new();
    private readonly Dictionary<string, long> _stageCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _stageCountsByTeam = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _rejectionReasons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _terminalStageCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _cancelReasons = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Team, int RoundId, int Slot, string PlanId), PositioningV4BotMovementTrack> _tracks = new();
    private readonly Dictionary<string, long> _readinessStateCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _navProgressClassCounts = new(StringComparer.Ordinal);

    public void RecordReadinessState(PositioningReadinessState state)
    {
        lock (_gate)
        {
            string key = state.ToString();
            _readinessStateCounts[key] = _readinessStateCounts.GetValueOrDefault(key) + 1;
        }
    }

    public void RecordNavProgressSample(NavProgressSample sample)
    {
        lock (_gate)
        {
            string key = sample.Classification.ToString();
            _navProgressClassCounts[key] = _navProgressClassCounts.GetValueOrDefault(key) + 1;
            var match = _tracks.Values.LastOrDefault(t => t.BotSlot == sample.Slot && string.Equals(t.PlanId, sample.PlanId, StringComparison.Ordinal));
            if (match != null)
            {
                match.CumulativeNavProgressUnits = sample.CumulativeNavProgressUnits;
                match.LastNavProgressClassification = key;
                match.LastRemainingNavDistanceUnits = sample.RemainingNavDistanceUnits;
            }
        }
    }

    public string MatchId { get; set; } = $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
    public Dictionary<string, bool> InitialFlags { get; } = new(StringComparer.Ordinal);
    public const float MovementStartThresholdUnits = 24.0f;
    public const float MovementObservedThresholdUnits = 40.0f;
    public const float ProgressingThresholdUnits = 65.0f;
    public const float ArrivalThresholdUnits2D = 95.0f;
    public const float ValidNearbyHoldRadiusUnits2D = 140.0f;
    public const float FacingSectorMaxYawErrorDeg = 28.0f;
    public const float HeldSustainedSeconds = 0.75f;

    /// <summary>
    /// Seção 13: Classificação canônica do status de chegada sem fabricar chegada a 0.00s.
    /// </summary>
    public static string ClassifyArrivalStatus(PositioningV4BotMovementTrack t)
    {
        if (t == null || t.OrdersPublishedCount <= 0)
            return "INSUFFICIENT_EVIDENCE";
        if (t.ArrivedRecorded)
        {
            if (t.MinDistToDestination2D.HasValue && t.MinDistToDestination2D.Value <= ArrivalThresholdUnits2D)
                return "ARRIVED";
            if (t.MinDistToDestination2D.HasValue && t.MinDistToDestination2D.Value <= ValidNearbyHoldRadiusUnits2D &&
                (t.HeldRecorded || t.FacingSectorRecorded))
                return "VALID_NEARBY_HOLD";
            return "ARRIVED";
        }
        string cancel = t.CancelReason ?? string.Empty;
        if (string.Equals(t.TerminalStage, "Superseded", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("AUTHORIZED_ROTATION", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("REPOSITION", StringComparison.OrdinalIgnoreCase))
            return "AUTHORIZED_REPOSITION";
        if (cancel.Contains("ENEMY_VISIBLE", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("DAMAGE", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("CONTACT", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("COMBAT", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("MEMBER_DEAD", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("BOT_DEATH", StringComparison.OrdinalIgnoreCase))
            return "COMBAT_INTERRUPTION";
        if (cancel.Contains("RECOVERY_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("RECOVERY_BUDGET_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("STUCK", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("EDGE", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("DEADLINE", StringComparison.OrdinalIgnoreCase) ||
            cancel.Contains("ROUTE", StringComparison.OrdinalIgnoreCase))
            return "PATH_FAILURE";
        if (t.OrdersPublishedCount > 0)
            return "NOT_REACHED";
        return "INSUFFICIENT_EVIDENCE";
    }

    public void RecordInitialFlags(
        PositioningV4FeatureFlags trFlags,
        CsBotManager.PositioningV4.CtFullTeam.PositioningV4CtFeatureFlags ctFlags)
    {
        lock (_gate)
        {
            InitialFlags["CSBOT_POSITIONING_V4_ENABLED"] = trFlags.PositioningV4Enabled;
            InitialFlags["CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED"] = trFlags.PositioningV4FullRouteExecutionEnabled;
            InitialFlags["CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"] = trFlags.PositioningV4TrTwoBotEnabled;
            InitialFlags["TR_IsFullRouteTrTwoBotActive"] = trFlags.IsFullRouteTrTwoBotActive;
            InitialFlags["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = ctFlags.PositioningV4CtFullTeamEnabled;
            InitialFlags["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = ctFlags.PositioningV4CtFiveBotEnabled;
            InitialFlags["CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED"] = ctFlags.PositioningV4CtRotationEnabled;
            InitialFlags["CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED"] = ctFlags.PositioningV4CtShadowOnlyEnabled;
            InitialFlags["CT_IsCtFullTeamActive"] = ctFlags.IsCtFullTeamActive;
            InitialFlags["CT_IsCtPhysicalControlActive"] = ctFlags.IsCtPhysicalControlActive;
        }
    }

    public void RecordStage(
        string stage,
        float serverTime,
        int tick,
        int roundId,
        string team,
        int botSlot,
        string planId,
        bool accepted,
        string reason,
        string controller,
        float? movedUnits2D = null,
        string? targetSpotId = null,
        int assignmentVersion = 0,
        string? coveredSectorId = null,
        string? cancelReason = null,
        string? successorPlanId = null,
        string? role = null)
    {
        lock (_gate)
        {
            _stageCounts[stage] = _stageCounts.GetValueOrDefault(stage) + 1;
            string teamKey = $"{team}:{stage}";
            _stageCountsByTeam[teamKey] = _stageCountsByTeam.GetValueOrDefault(teamKey) + 1;
            if (!accepted && !string.IsNullOrWhiteSpace(reason))
            {
                string rKey = $"{team}:{stage}:{reason}";
                _rejectionReasons[rKey] = _rejectionReasons.GetValueOrDefault(rKey) + 1;
            }

            if (_events.Count < 1536)
            {
                _events.Add(new PositioningV4AuthorityEvent(
                    stage, MathF.Round(serverTime, 3), tick, roundId, team, botSlot, planId, accepted, reason, controller,
                    movedUnits2D.HasValue ? MathF.Round(movedUnits2D.Value, 1) : null, targetSpotId,
                    MatchId, assignmentVersion, coveredSectorId, cancelReason, successorPlanId, role));
            }
        }
    }

    public void RegisterOrderPublishedAndObserveMovement(
        float serverTime,
        int tick,
        int roundId,
        string team,
        int botSlot,
        string planId,
        string controller,
        float curX,
        float curY,
        bool orderConsumedByLocomotion,
        string orderDetail,
        string? tacticName = null)
    {
        bool emitFirstPublished = false;
        bool emitFirstConsumed = false;
        bool emitMovement = false;
        float movedNow = 0f;

        lock (_gate)
        {
            var key = (team, roundId, botSlot, planId);
            if (!_tracks.TryGetValue(key, out var tr))
            {
                tr = new PositioningV4BotMovementTrack
                {
                    MatchId = MatchId,
                    RoundId = roundId,
                    Team = team,
                    BotSlot = botSlot,
                    PlanId = planId,
                    Controller = controller,
                    StartX = curX,
                    StartY = curY,
                    OrderTick = tick,
                    StartedAt = serverTime,
                    TacticName = tacticName ?? string.Empty,
                    TerminalStage = "Started",
                    LastObsX = curX,
                    LastObsY = curY,
                    LastObsTime = serverTime,
                    HasLastObs = true
                };
                _tracks[key] = tr;
            }
            else if (string.IsNullOrEmpty(tr.TacticName) && !string.IsNullOrEmpty(tacticName))
            {
                tr.TacticName = tacticName;
            }

            tr.OrdersPublishedCount++;
            if (tr.OrdersPublishedCount == 1) emitFirstPublished = true;
            if (orderConsumedByLocomotion)
            {
                tr.OrdersConsumedCount++;
                if (tr.OrdersConsumedCount == 1) emitFirstConsumed = true;
            }

            float dx = curX - tr.StartX;
            float dy = curY - tr.StartY;
            movedNow = MathF.Sqrt(dx * dx + dy * dy);
            if (movedNow > tr.MaxMovedUnits2D) tr.MaxMovedUnits2D = movedNow;
            if (!tr.MovementEventRecorded && tr.MaxMovedUnits2D >= MovementObservedThresholdUnits)
            {
                tr.MovementEventRecorded = true;
                emitMovement = true;
            }
        }

        if (emitFirstPublished)
        {
            RecordStage("OrdersPublished", serverTime, tick, roundId, team, botSlot, planId, true, orderDetail, controller);
        }
        if (emitFirstConsumed)
        {
            RecordStage("OrdersConsumed", serverTime, tick, roundId, team, botSlot, planId, true, orderDetail, controller);
        }
        if (emitMovement)
        {
            RecordStage("MovementObserved", serverTime, tick, roundId, team, botSlot, planId, true,
                $"Moved2D>={MovementObservedThresholdUnits:F0}u", controller, movedUnits2D: movedNow);
        }
    }

    public void ObservePhysicalProgressionAndOrientation(
        float serverTime,
        int tick,
        int roundId,
        string team,
        int botSlot,
        string planId,
        string controller,
        int assignmentVersion,
        string role,
        string destinationSpotId,
        string coveredSectorId,
        float curX,
        float curY,
        float curZ,
        float eyeYawDeg,
        float targetX,
        float targetY,
        float targetZ,
        float? lookTargetX,
        float? lookTargetY,
        bool executorArrived)
    {
        bool emitProgressing = false;
        bool emitArrived = false;
        bool emitFacing = false;
        bool emitHeld = false;
        float movedNow = 0f;
        float distDest2D = MathF.Sqrt((targetX - curX) * (targetX - curX) + (targetY - curY) * (targetY - curY));
        float? yawErrDeg = null;
        if (lookTargetX.HasValue && lookTargetY.HasValue)
        {
            float lx = lookTargetX.Value - curX;
            float ly = lookTargetY.Value - curY;
            if (lx * lx + ly * ly >= 16f)
            {
                float desiredYaw = MathF.Atan2(ly, lx) * (180f / MathF.PI);
                float diff = (desiredYaw - eyeYawDeg) % 360f;
                if (diff > 180f) diff -= 360f;
                if (diff < -180f) diff += 360f;
                yawErrDeg = MathF.Abs(diff);
            }
        }

        lock (_gate)
        {
            var key = (team, roundId, botSlot, planId);
            if (!_tracks.TryGetValue(key, out var tr))
            {
                tr = new PositioningV4BotMovementTrack
                {
                    MatchId = MatchId,
                    RoundId = roundId,
                    Team = team,
                    BotSlot = botSlot,
                    PlanId = planId,
                    AssignmentVersion = assignmentVersion,
                    Role = role,
                    Controller = controller,
                    DestinationSpotId = destinationSpotId,
                    DestinationX = targetX,
                    DestinationY = targetY,
                    DestinationZ = targetZ,
                    CoveredSectorId = coveredSectorId,
                    StartX = curX,
                    StartY = curY,
                    OrderTick = tick,
                    StartedAt = serverTime,
                    TerminalStage = "Started",
                    LastObsX = curX,
                    LastObsY = curY,
                    LastObsTime = serverTime,
                    HasLastObs = true
                };
                _tracks[key] = tr;
            }
            else
            {
                tr.AssignmentVersion = Math.Max(tr.AssignmentVersion, assignmentVersion);
                if (!string.IsNullOrEmpty(role)) tr.Role = role;
                if (!string.IsNullOrEmpty(destinationSpotId)) tr.DestinationSpotId = destinationSpotId;
                tr.DestinationX = targetX;
                tr.DestinationY = targetY;
                tr.DestinationZ = targetZ;
                if (!string.IsNullOrEmpty(coveredSectorId)) tr.CoveredSectorId = coveredSectorId;
            }

            if (tr.HasLastObs)
            {
                float dtObs = serverTime - tr.LastObsTime;
                if (dtObs > 0f && dtObs <= 1.0f)
                {
                    float sdx = curX - tr.LastObsX;
                    float sdy = curY - tr.LastObsY;
                    float step2D = MathF.Sqrt(sdx * sdx + sdy * sdy);
                    tr.DistanceTraveled2D += step2D;
                    if (!tr.ArrivedRecorded && step2D < 1.0f)
                        tr.IdleTimeS += dtObs;
                }
            }
            tr.LastObsX = curX;
            tr.LastObsY = curY;
            tr.LastObsTime = serverTime;
            tr.HasLastObs = true;

            movedNow = MathF.Sqrt((curX - tr.StartX) * (curX - tr.StartX) + (curY - tr.StartY) * (curY - tr.StartY));
            if (movedNow > tr.MaxMovedUnits2D) tr.MaxMovedUnits2D = movedNow;
            if (!tr.MovementStartRecorded && movedNow >= MovementStartThresholdUnits)
            {
                tr.MovementStartRecorded = true;
                tr.MovementStartTick = tick;
                tr.MovementStartedAt = serverTime;
                tr.SpawnExitTimeS = tr.StartedAt.HasValue ? MathF.Max(0f, serverTime - tr.StartedAt.Value) : 0f;
            }
            if (!tr.MinDistToDestination2D.HasValue || distDest2D < tr.MinDistToDestination2D.Value)
            {
                tr.MinDistToDestination2D = distDest2D;
            }
            if (yawErrDeg.HasValue) tr.LastYawErrorDeg = yawErrDeg.Value;

            if (!tr.ProgressingRecorded && movedNow >= ProgressingThresholdUnits)
            {
                tr.ProgressingRecorded = true;
                tr.ProgressingAt = serverTime;
                if (!tr.ArrivedRecorded) tr.TerminalStage = "Progressing";
                emitProgressing = true;
            }

            // Seção 13 + TAC-02: nunca marca chegada longe do destino (ex.: HoldStop em fila de egress no spawn)
            bool arrivedNow = distDest2D <= ArrivalThresholdUnits2D ||
                              (executorArrived && distDest2D <= ValidNearbyHoldRadiusUnits2D);
            if (!tr.ArrivedRecorded && arrivedNow)
            {
                tr.ArrivedRecorded = true;
                tr.ArrivedAt = serverTime;
                tr.ArrivalTick = tick;
                tr.TerminalStage = "Arrived";
                emitArrived = true;
            }

            if (tr.ArrivedRecorded && yawErrDeg.HasValue && yawErrDeg.Value <= FacingSectorMaxYawErrorDeg)
            {
                if (!tr.FacingStartedAt.HasValue) tr.FacingStartedAt = serverTime;
                tr.HoldTimeS = MathF.Max(tr.HoldTimeS, serverTime - tr.FacingStartedAt.Value);
                if (!tr.FacingSectorRecorded)
                {
                    tr.FacingSectorRecorded = true;
                    tr.FacingSectorAt = serverTime;
                    tr.TerminalStage = "FacingSector";
                    emitFacing = true;
                }
                if (serverTime - tr.FacingStartedAt.Value >= HeldSustainedSeconds)
                {
                    tr.HeldUntil = serverTime;
                    if (!tr.HeldRecorded)
                    {
                        tr.HeldRecorded = true;
                        tr.TerminalStage = "Held";
                        emitHeld = true;
                    }
                }
            }
            else if (tr.ArrivedRecorded)
            {
                tr.FacingStartedAt = null;
            }
        }

        if (emitProgressing)
            RecordStage("Progressing", serverTime, tick, roundId, team, botSlot, planId, true,
                $"Moved2D={movedNow:F0}u", controller, movedUnits2D: movedNow, targetSpotId: destinationSpotId,
                assignmentVersion: assignmentVersion, coveredSectorId: coveredSectorId, role: role);
        if (emitArrived)
            RecordStage("Arrived", serverTime, tick, roundId, team, botSlot, planId, true,
                $"DistDest2D={distDest2D:F1}u(exec={executorArrived})", controller, movedUnits2D: movedNow,
                targetSpotId: destinationSpotId, assignmentVersion: assignmentVersion, coveredSectorId: coveredSectorId, role: role);
        if (emitFacing)
            RecordStage("FacingSector", serverTime, tick, roundId, team, botSlot, planId, true,
                $"YawErr={yawErrDeg!.Value:F1}deg", controller, movedUnits2D: movedNow,
                targetSpotId: destinationSpotId, assignmentVersion: assignmentVersion, coveredSectorId: coveredSectorId, role: role);
        if (emitHeld)
            RecordStage("Held", serverTime, tick, roundId, team, botSlot, planId, true,
                $"Sustained>={HeldSustainedSeconds:F2}s", controller, movedUnits2D: movedNow,
                targetSpotId: destinationSpotId, assignmentVersion: assignmentVersion, coveredSectorId: coveredSectorId, role: role);
    }

    public void RecordTerminalOutcome(
        string team,
        int roundId,
        int botSlot,
        string planId,
        string terminalStage,
        string cancelReason,
        string successorPlanId,
        float serverTime,
        int tick,
        string controller = "")
    {
        bool emit = false;
        string spot = "";
        string sector = "";
        string role = "";
        int ver = 0;

        lock (_gate)
        {
            var key = (team, roundId, botSlot, planId);
            if (_tracks.TryGetValue(key, out var tr) && !tr.TerminalRecorded)
            {
                tr.TerminalRecorded = true;
                // Não rebaixa um bot que já atingiu Held para Cancelled sem informar razão explícita
                if (!tr.HeldRecorded || terminalStage is "Superseded" or "MemberLost" or "Cancelled")
                {
                    tr.TerminalStage = terminalStage;
                }
                tr.CancelReason = cancelReason ?? string.Empty;
                tr.SuccessorPlanId = successorPlanId ?? string.Empty;
                spot = tr.DestinationSpotId;
                sector = tr.CoveredSectorId;
                role = tr.Role;
                ver = tr.AssignmentVersion;
                string tsKey = $"{team}:{tr.TerminalStage}";
                _terminalStageCounts[tsKey] = _terminalStageCounts.GetValueOrDefault(tsKey) + 1;
                if (!string.IsNullOrWhiteSpace(cancelReason))
                {
                    string cKey = $"{team}:{cancelReason}";
                    _cancelReasons[cKey] = _cancelReasons.GetValueOrDefault(cKey) + 1;
                }
                emit = true;
            }
        }

        if (emit)
        {
            RecordStage($"Terminal_{terminalStage}", serverTime, tick, roundId, team, botSlot, planId,
                accepted: terminalStage is "Held" or "Arrived" or "FacingSector" or "Superseded",
                reason: cancelReason,
                controller: controller,
                targetSpotId: spot,
                assignmentVersion: ver,
                coveredSectorId: sector,
                cancelReason: cancelReason,
                successorPlanId: successorPlanId,
                role: role);
        }
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"positioning_v4_authority_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        lock (_gate)
        {
            var tracksList = _tracks.Values.ToList();
            int totalOrders = tracksList.Count;
            int arrivedCount = tracksList.Count(t => t.ArrivedRecorded);
            int facingCount = tracksList.Count(t => t.FacingSectorRecorded);
            int heldCount = tracksList.Count(t => t.HeldRecorded);
            var windowTracks = tracksList.Where(t => string.Equals(t.Role, "WINDOW_CONTROL", StringComparison.OrdinalIgnoreCase)).ToList();
            int windowArrivedCount = windowTracks.Count(t => t.ArrivedRecorded);
            int windowFacingCount = windowTracks.Count(t => t.FacingSectorRecorded);
            int windowHeldCount = windowTracks.Count(t => t.HeldRecorded);
            float? windowHoldTimeP50 = null;
            if (windowTracks.Count > 0)
            {
                var holds = windowTracks.Select(t => t.HoldTimeS).OrderBy(v => v).ToArray();
                if (holds.Length > 0)
                    windowHoldTimeP50 = MathF.Round(holds[holds.Length / 2], 3);
            }

            var byTeamRole = tracksList
                .GroupBy(t => $"{t.Team}:{(string.IsNullOrEmpty(t.Role) ? "UNKNOWN" : t.Role)}")
                .ToDictionary(g => g.Key, g =>
                {
                    int ord = g.Count();
                    int arr = g.Count(x => x.ArrivedRecorded);
                    int fac = g.Count(x => x.FacingSectorRecorded);
                    int hld = g.Count(x => x.HeldRecorded);
                    return new
                    {
                        orders = ord,
                        arrived = arr,
                        facing_sector = fac,
                        held = hld,
                        arrivals_over_orders = ord > 0 ? MathF.Round((float)arr / ord, 4) : (float?)null,
                        facing_over_arrivals = arr > 0 ? MathF.Round((float)fac / arr, 4) : (float?)null,
                        held_over_arrivals = arr > 0 ? MathF.Round((float)hld / arr, 4) : (float?)null
                    };
                });

            var arrivalStatusCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in tracksList)
            {
                string st = ClassifyArrivalStatus(t);
                arrivalStatusCounts[st] = arrivalStatusCounts.GetValueOrDefault(st) + 1;
            }

            var payload = new
            {
                schema = "csbot.positioning_v4_authority_audit.v3",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                match_id = MatchId,
                data_nature = "REAL",
                initial_flags = InitialFlags,
                stage_counts = _stageCounts,
                stage_counts_by_team = _stageCountsByTeam,
                terminal_stage_counts = _terminalStageCounts,
                cancel_reasons = _cancelReasons,
                rejection_reasons = _rejectionReasons,
                bot_tracks_count = totalOrders,
                bot_tracks_with_movement_observed = tracksList.Count(t => t.MovementEventRecorded),
                arrivals_count = arrivedCount,
                facing_sector_count = facingCount,
                held_count = heldCount,
                window_control_arrivals_count = windowArrivedCount,
                window_control_facing_count = windowFacingCount,
                window_control_held_count = windowHeldCount,
                window_control_hold_time_p50_s = windowHoldTimeP50,
                arrivals_over_orders = totalOrders > 0 ? MathF.Round((float)arrivedCount / totalOrders, 4) : (float?)null,
                facing_over_arrivals = arrivedCount > 0 ? MathF.Round((float)facingCount / arrivedCount, 4) : (float?)null,
                held_over_arrivals = arrivedCount > 0 ? MathF.Round((float)heldCount / arrivedCount, 4) : (float?)null,
                arrival_status_counts = arrivalStatusCounts,
                breakdown_by_team_role = byTeamRole,
                readiness_state_counts = _readinessStateCounts,
                nav_progress_classification_counts = _navProgressClassCounts,
                bot_tracks = tracksList.Select(t => new
                {
                    t.MatchId,
                    t.RoundId,
                    t.Team,
                    t.BotSlot,
                    t.PlanId,
                    t.AssignmentVersion,
                    t.Role,
                    tactic_name = t.TacticName,
                    t.Controller,
                    t.DestinationSpotId,
                    t.CoveredSectorId,
                    t.OrdersPublishedCount,
                    t.OrdersConsumedCount,
                    order_tick = t.OrderTick,
                    movement_start_tick = t.MovementStartTick,
                    arrival_tick = t.ArrivalTick,
                    max_moved_units_2d = MathF.Round(t.MaxMovedUnits2D, 1),
                    distance_traveled_2d = MathF.Round(t.DistanceTraveled2D, 1),
                    min_dist_dest_2d = t.MinDistToDestination2D.HasValue ? MathF.Round(t.MinDistToDestination2D.Value, 1) : (float?)null,
                    last_yaw_err_deg = t.LastYawErrorDeg.HasValue ? MathF.Round(t.LastYawErrorDeg.Value, 1) : (float?)null,
                    started_at = t.StartedAt,
                    movement_started_at = t.MovementStartedAt,
                    spawn_exit_time_s = t.SpawnExitTimeS.HasValue ? MathF.Round(t.SpawnExitTimeS.Value, 3) : (float?)null,
                    progressing_at = t.ProgressingAt,
                    arrived_at = t.ArrivedAt,
                    elapsed_arrival_s = (t.ArrivedRecorded && t.ArrivedAt.HasValue && t.StartedAt.HasValue)
                        ? MathF.Round(MathF.Max(0f, t.ArrivedAt.Value - t.StartedAt.Value), 3)
                        : (float?)null,
                    idle_time_s = MathF.Round(t.IdleTimeS, 3),
                    hold_time_s = MathF.Round(t.HoldTimeS, 3),
                    facing_sector_at = t.FacingSectorAt,
                    held_until = t.HeldUntil,
                    movement_observed = t.MovementEventRecorded,
                    arrived = t.ArrivedRecorded,
                    facing_sector = t.FacingSectorRecorded,
                    held = t.HeldRecorded,
                    arrival_status = ClassifyArrivalStatus(t),
                    terminal_stage = t.TerminalStage,
                    cancel_reason = t.CancelReason,
                    exit_reason = t.CancelReason,
                    successor_plan_id = t.SuccessorPlanId,
                    successor_order = t.SuccessorPlanId,
                    cumulative_nav_progress_units = Math.Round(t.CumulativeNavProgressUnits, 1),
                    last_nav_progress_classification = t.LastNavProgressClassification,
                    last_remaining_nav_distance_units = t.LastRemainingNavDistanceUnits.HasValue ? Math.Round(t.LastRemainingNavDistanceUnits.Value, 1) : (double?)null
                }).ToList(),
                events_count = _events.Count,
                events = _events
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        return path;
    }
}
