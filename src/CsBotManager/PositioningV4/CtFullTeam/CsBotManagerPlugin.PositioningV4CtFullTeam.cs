using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;

namespace CsBotManager;

public partial class CsBotManagerPlugin
{
    private PositioningV4CtFullTeamExecutionCoordinator? _positioningV4CtCoordinator;
    private const float CtV4RecentHostileDamageWindowSeconds = 1.5f;
    private readonly Dictionary<int, float> _v4CtRecentHostileDamageBySlot = new();
    private readonly List<int> _v4CtMemberSlotsTickBuffer = new(5);
    private string _activeCtV4TacticName = string.Empty;
    private int _lastCtV4RotationRoundId = -1;
    private int _v4MapStartSeen;

    internal static (bool ShouldPreempt, bool ShouldWriteLookAt) EvaluateCtV4VisualThreatPreemption(
        bool nativeVisible,
        bool yieldToNativeCombat,
        bool hasVisualConfirmedThreat,
        bool hasAimPoint)
    {
        bool shouldPreempt = nativeVisible || yieldToNativeCombat || hasVisualConfirmedThreat;
        bool shouldWriteLookAt = shouldPreempt && !nativeVisible && hasVisualConfirmedThreat && hasAimPoint;
        return (shouldPreempt, shouldWriteLookAt);
    }

    internal CtDefenseController? CtControllerRef => _ctController;

    internal bool IsCtV4ControllingSlot(int slot) =>
        _positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true;

    internal void FlushCtV4TelemetryForControlledScenario()
    {
        try { _positioningV4CtCoordinator?.Telemetry?.FlushTraceQueue(TimeSpan.FromSeconds(2)); } catch { }
    }

    internal void TickControlledCtV4ForScenario() => UpdatePositioningV4CtFullTeamTick();

    internal long GetCtV4TraceRecordsWritten() => _positioningV4CtCoordinator?.Telemetry?.TraceRecordsWritten ?? 0;

    internal bool TryStartControlledCtV4PassiveTest(
        List<CCSPlayerController> ctBots,
        out int midControlSlot,
        out float midSpotX,
        out float midSpotY,
        out int memberLossesBefore,
        out string error)
    {
        midControlSlot = -1;
        midSpotX = 0f; midSpotY = 0f;
        memberLossesBefore = 0;
        error = string.Empty;
        if (_positioningV4CtCoordinator == null)
        {
            error = "CtCoordinatorNull";
            return false;
        }
        if (!_positioningV4CtCoordinator.Flags.IsCtFullTeamActive)
        {
            error = "CtFlagsDisabled(IsCtFullTeamActive=False)";
            return false;
        }
        var profile = _mapProfileManager?.CurrentProfile;
        if (profile?.Spots == null) { error = "MapProfileMissing"; return false; }
        var freezeBots = new List<CtFreezeBotInput>();
        foreach (var b in ctBots)
        {
            if (b == null || !b.IsValid || !b.PawnIsAlive || b.PlayerPawn.Value?.AbsOrigin == null) continue;
            var pos = b.PlayerPawn.Value.AbsOrigin;
            freezeBots.Add(new CtFreezeBotInput(b.Slot, true, b.PawnHasDefuser, pos.X, pos.Y, pos.Z));
        }
        var candidateSpots = new List<CtSpotInput>();
        foreach (var sp in profile.Spots)
        {
            if (!PositioningV4CtFullTeamPlanner.CertifiedCtDefensiveSpots.TryGetValue(sp.Id, out string? sec)) continue;
            candidateSpots.Add(new CtSpotInput(sp.Id, sec, sp.X, sp.Y, sp.Z, sp.Yaw));
        }
        int tick = Server.TickCount;
        var plan = _positioningV4CtCoordinator.Planner.BuildFreezeTimePlan(
            99, Server.MapName ?? "de_mirage",
            CtHashUtil.Sha256Hex($"w41_passive|{tick}|{freezeBots.Count}"),
            freezeBots, candidateSpots, _positioningV4CtCoordinator.Flags,
            targetParticipants: Math.Clamp(freezeBots.Count, 2, 5),
            forcedIntent: CtTeamIntent.PASSIVE_DEFAULT,
            nav: NavMeshGraph.Default,
            enforceCertifiedActiveScope: true);
        if (plan == null) { error = $"PlanNull(bots={freezeBots.Count})"; return false; }
        if (!_positioningV4CtCoordinator.TryCommitFreezePlan(plan, tick, s => CanAcquireExclusiveSlotOwner(s, "V4_CT")))
        {
            error = "CommitFailed";
            return false;
        }
        var mid = plan.Members.FirstOrDefault(m => m.Role == CtRoleType.MID_CONTROL);
        if (mid == null) { error = "NoMidControlMember"; return false; }
        midControlSlot = mid.Slot;
        midSpotX = (float)mid.TargetX;
        midSpotY = (float)mid.TargetY;
        memberLossesBefore = _positioningV4CtCoordinator.Telemetry?.MemberLosses ?? 0;
        foreach (var m in plan.Members)
        {
            _locomotionDriver.ClearNavigation(m.Slot);
            var pb = Utilities.GetPlayerFromSlot(m.Slot)?.PlayerPawn.Value?.Bot;
            if (pb != null) pb.IsStopping = false;
        }
        return true;
    }

    internal bool TryTriggerControlledCtV4RotationToA(out int memberLossesAfter, out int rotatedCount, out string reason) =>
        TryTriggerControlledCtV4Rotation("A", out memberLossesAfter, out rotatedCount, out reason);

    internal bool TryTriggerControlledCtV4Rotation(string targetSite, out int memberLossesAfter, out int rotatedCount, out string reason)
    {
        memberLossesAfter = _positioningV4CtCoordinator?.Telemetry?.MemberLosses ?? 0;
        rotatedCount = 0;
        reason = string.Empty;
        var plan = _positioningV4CtCoordinator?.ActivePlan;
        if (_positioningV4CtCoordinator == null || plan == null) { reason = "NoActiveCtPlan"; return false; }
        int tick = Server.TickCount;
        var info = new CtInformationSnapshot(tick, 400.0, true, false, true, false, true, false, false, false, false, targetSite, _positioningV4CtCoordinator.ActiveLeaseCount, false);
        var rot = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, info, rotationFlagEnabled: true);
        reason = rot.Reason;
        if (!rot.Allowed || rot.RotatingSlots.Count == 0) return false;
        bool ok = _positioningV4CtCoordinator.ReleaseSlotsForAuthorizedRotation(rot.RotatingSlots, tick, targetSite, rot.Reason);
        rotatedCount = ok ? rot.RotatingSlots.Count : 0;
        memberLossesAfter = _positioningV4CtCoordinator.Telemetry?.MemberLosses ?? 0;
        return ok;
    }

    internal bool TryTriggerControlledCtV4MemberLoss(int victimSlot, out string decision, out int activeLeasesAfter)
    {
        decision = "NO_ACTIVE_PLAN";
        activeLeasesAfter = _positioningV4CtCoordinator?.ActiveLeaseCount ?? 0;
        if (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.IsActive)
            return false;
        int tick = Server.TickCount;
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        var ctPlanId = _positioningV4CtCoordinator.ActivePlan?.CtTeamPlanId;
        var ctSlots = _positioningV4CtCoordinator.ActivePlan?.Members.Select(m => m.Slot).ToArray() ?? Array.Empty<int>();
        var dec = _positioningV4CtCoordinator.HandleConfirmedMemberLoss(
            victimSlot, tick, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, _isBombPlanted);
        decision = dec.ToString();
        RestoreCtV4TeamToUtilityAi(new[] { victimSlot }, roundId, tick, "CONTROLLED_MEMBER_DEAD_CONFIRMED", ctPlanId);
        if (dec is CtDegradedPolicyDecision.CANCEL_FULL_TEAM or CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
        {
            var rem = ctSlots.Where(s => s != victimSlot).ToArray();
            if (rem.Length > 0)
                RestoreCtV4TeamToUtilityAi(rem, roundId, tick, decision, ctPlanId);
        }
        activeLeasesAfter = _positioningV4CtCoordinator.ActiveLeaseCount;
        return true;
    }

    internal (bool IsControlled, string Role, string SpotId, int ActiveLeases, int MemberLosses) GetControlledCtV4MemberState(int slot)
    {
        var coord = _positioningV4CtCoordinator;
        if (coord == null) return (false, string.Empty, string.Empty, 0, 0);
        var member = coord.ActivePlan?.Members.FirstOrDefault(m => m.Slot == slot);
        return (
            coord.IsSlotControlledByCtV4(slot),
            member?.Role.ToString() ?? string.Empty,
            member?.TargetSpotId ?? string.Empty,
            coord.ActiveLeaseCount,
            coord.Telemetry?.MemberLosses ?? 0);
    }

    internal (bool IsActive, int ActiveLeases, int MemberLosses, int CombatPreempted, int PlansCompleted, int PlansCancelled) GetControlledCtV4TeamSnapshot()
    {
        var coord = _positioningV4CtCoordinator;
        if (coord == null) return (false, 0, 0, 0, 0, 0);
        return (
            coord.IsActive,
            coord.ActiveLeaseCount,
            coord.Telemetry?.MemberLosses ?? 0,
            coord.CombatPreemptedCount,
            coord.Telemetry?.PlansCompleted ?? 0,
            coord.Telemetry?.PlansCancelled ?? 0);
    }

    internal bool TryStartControlledCtV4StandardTest(
        List<CCSPlayerController> ctBots,
        out Dictionary<int, (string Role, string SpotId, float X, float Y, float Z, float Yaw)> assignments,
        out string error)
    {
        assignments = new Dictionary<int, (string, string, float, float, float, float)>();
        error = string.Empty;
        if (_positioningV4CtCoordinator == null) { error = "CtCoordinatorNull"; return false; }
        if (!_positioningV4CtCoordinator.Flags.IsCtFullTeamActive) { error = "CtFlagsDisabled(IsCtFullTeamActive=False)"; return false; }
        var profile = _mapProfileManager?.CurrentProfile;
        if (profile?.Spots == null) { error = "MapProfileMissing"; return false; }
        var freezeBots = new List<CtFreezeBotInput>();
        foreach (var b in ctBots)
        {
            if (b == null || !b.IsValid || !b.PawnIsAlive || b.PlayerPawn.Value?.AbsOrigin == null) continue;
            var pos = b.PlayerPawn.Value.AbsOrigin;
            freezeBots.Add(new CtFreezeBotInput(b.Slot, true, b.PawnHasDefuser, pos.X, pos.Y, pos.Z));
        }
        var candidateSpots = new List<CtSpotInput>();
        foreach (var sp in profile.Spots)
        {
            if (!PositioningV4CtFullTeamPlanner.CertifiedCtDefensiveSpots.TryGetValue(sp.Id, out string? sec)) continue;
            candidateSpots.Add(new CtSpotInput(sp.Id, sec, sp.X, sp.Y, sp.Z, sp.Yaw));
        }
        int tick = Server.TickCount;
        var plan = _positioningV4CtCoordinator.Planner.BuildFreezeTimePlan(
            98, Server.MapName ?? "de_mirage",
            CtHashUtil.Sha256Hex($"b3_std|{tick}|{freezeBots.Count}"),
            freezeBots, candidateSpots, _positioningV4CtCoordinator.Flags,
            targetParticipants: Math.Clamp(freezeBots.Count, 2, 5),
            forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: NavMeshGraph.Default,
            enforceCertifiedActiveScope: true);
        if (plan == null) { error = $"PlanNull(bots={freezeBots.Count})"; return false; }
        if (!_positioningV4CtCoordinator.TryCommitFreezePlan(plan, tick, s => CanAcquireExclusiveSlotOwner(s, "V4_CT")))
        {
            error = "CommitFailed";
            return false;
        }
        _lastCtV4RotationRoundId = -1;
        foreach (var m in plan.Members)
        {
            var sp = _mapProfileManager?.GetSpotById(m.TargetSpotId);
            assignments[m.Slot] = (m.Role.ToString(), m.TargetSpotId, (float)m.TargetX, (float)m.TargetY, (float)m.TargetZ, sp?.Yaw ?? (float)m.WatchIntent.ExpectedWatchYaw);
            _locomotionDriver.ClearNavigation(m.Slot);
            var pb = Utilities.GetPlayerFromSlot(m.Slot)?.PlayerPawn.Value?.Bot;
            if (pb != null) pb.IsStopping = false;
        }
        return true;
    }

    internal void TriggerControlledBombPlantedForCtRetake(string site, List<CCSPlayerController> ctBots, Vector bombPos)
    {
        _isBombPlanted = true;
        if (_positioningV4CtCoordinator != null && _positioningV4CtCoordinator.IsActive)
        {
            var ctPlanId = _positioningV4CtCoordinator.ActivePlan?.CtTeamPlanId;
            int roundId = _positioningV4CtCoordinator.ActivePlan?.RoundId ?? Math.Max(1, _ctScore + _trScore + 1);
            var ctSlots = _positioningV4CtCoordinator.ActivePlan?.Members
                .Where(m => _positioningV4CtCoordinator.IsSlotControlledByCtV4(m.Slot))
                .Select(m => m.Slot)
                .ToArray() ?? Array.Empty<int>();
            int tick = Server.TickCount;
            _positioningV4CtCoordinator.CancelAndRestoreUtilityAi("BOMB_PLANTED", tick);
            if (ctSlots.Length > 0)
                RestoreCtV4TeamToUtilityAi(ctSlots, roundId, tick, "BOMB_PLANTED", ctPlanId);
        }
        var ctPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist) ?? new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" };
        _ctController?.ReportBombConfirmed(site, ctPlan, ctBots);
        _locomotionDriver.NotifyBombState(true, bombPos, isSaveActive: false, ctBots, bombEntityId: 0);
    }

    internal void ResetControlledBombState()
    {
        _isBombPlanted = false;
        _locomotionDriver.NotifyBombState(false, null, isSaveActive: false, null, bombEntityId: 0);
    }

    private void InitPositioningV4CtFullTeamCoordinator(string? sessionId = null)
    {
        var flags = PositioningV4CtFeatureFlags.FromEnvironmentOrDefault();
        string logDir = Path.Combine(ModuleDirectory, "logs");
        string effSessionId = sessionId ?? _v4AuthorityAudit.MatchId;
        _positioningV4CtCoordinator?.OnRoundEndOrUnload(0, "PLUGIN_UNLOAD");
        _positioningV4CtCoordinator = new PositioningV4CtFullTeamExecutionCoordinator(flags, logDir, effSessionId);
        if (_positioningV4Coordinator != null)
        {
            _v4AuthorityAudit.RecordInitialFlags(_positioningV4Coordinator.Flags, flags);
        }
    }

    private void TryStartPositioningV4CtFullTeamOnFreezeEnd(List<CCSPlayerController> ctBots)
    {
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;
        float now = Server.CurrentTime;
        _v4AuthorityAudit.RecordStage("PlanningRequested", now, tick, roundId, "CT", -1, "", true, "FreezeEndCtFullTeamCheck", "PositioningV4CtFullTeamExecutionCoordinator");

        if (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.Flags.IsCtFullTeamActive)
        {
            _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "CT", -1, "", false, "FlagsDisabled_IsCtFullTeamActive=False", "PositioningV4CtFullTeamExecutionCoordinator");
            return;
        }

        _v4CtRecentHostileDamageBySlot.Clear();
        var profile = _mapProfileManager?.CurrentProfile;
        if (profile?.Spots == null)
        {
            _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "CT", -1, "", false, "MapProfileSpotsMissing", "PositioningV4CtFullTeamExecutionCoordinator");
            return;
        }

        var nav = NavMeshGraph.Default;
        string mapId = Server.MapName ?? "de_mirage";

        var freezeBots = new List<CtFreezeBotInput>();
        foreach (var b in ctBots)
        {
            if (b == null || !b.IsValid || !b.PawnIsAlive) continue;
            var pos = b.PlayerPawn.Value?.AbsOrigin;
            if (pos == null) continue;
            bool hasKit = b.PlayerPawn.Value?.ItemServices != null && b.PawnHasDefuser;
            freezeBots.Add(new CtFreezeBotInput(b.Slot, true, hasKit, pos.X, pos.Y, pos.Z));
        }

        var candidateSpots = new List<CtSpotInput>();
        foreach (var sp in profile.Spots)
        {
            if (!PositioningV4CtFullTeamPlanner.CertifiedCtDefensiveSpots.TryGetValue(sp.Id, out string? sec))
                continue;
            candidateSpots.Add(new CtSpotInput(sp.Id, sec, sp.X, sp.Y, sp.Z, sp.Yaw));
        }

        var activeCtPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);
        if (!PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
                activeCtPlan?.SelectedTactic,
                activeCtPlan?.TacticName,
                activeCtPlan?.PlayId,
                activeCtPlan?.PlayTier == PlayTier.Tier3_Cheese,
                out CtTeamIntent? mappedIntent,
                out string compatReason))
        {
            _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "CT", -1, "", false, compatReason, "PositioningV4CtFullTeamPlanner");
            Console.WriteLine($"[V4_CT_DEFERRED_TO_IGL] round={roundId} reason={compatReason}");
            return;
        }

        string? humanOccupiedSector = null;
        var ctHuman = GetActivePlayers().FirstOrDefault(p => !p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
        if (ctHuman != null)
        {
            bool isStack = CsBotManager.Domain.HumanCtPositionPolicy.IsStackOrGambleTactic(
                activeCtPlan?.SelectedTactic, activeCtPlan?.TacticName, out _);
            if (!isStack)
            {
                if (_roleManager != null && _roleManager.IsHumanPositionLocked && !string.IsNullOrWhiteSpace(_roleManager.LockedSectorName))
                {
                    humanOccupiedSector = CsBotManager.Domain.HumanCtPositionPolicy.ResolveHumanOccupiedSectorForV4(
                        _roleManager.IsHumanPositionLocked,
                        _roleManager.LockedSectorName,
                        activeCtPlan?.SelectedTactic,
                        activeCtPlan?.TacticName);
                }
                else if (_roleManager != null && !string.IsNullOrWhiteSpace(_roleManager.GetClaimedPosition(ctHuman.Slot)))
                {
                    var claimedSite = CsBotManager.Tactics.MapSiteResolver.Resolve(_roleManager.GetClaimedPosition(ctHuman.Slot), profile != null ? _mapProfileManager : null).Site;
                    humanOccupiedSector = claimedSite switch
                    {
                        CsBotManager.Domain.ResolvedSite.A => "A",
                        CsBotManager.Domain.ResolvedSite.B => "B",
                        CsBotManager.Domain.ResolvedSite.Mid => "Mid",
                        _ => null
                    };
                }
                else if (ctHuman.PlayerPawn.Value?.AbsOrigin is { } hPos)
                {
                    var sec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(hPos.X, hPos.Y, hPos.Z);
                    if (sec.AssociatedBomb is "A" or "B" or "Mid")
                    {
                        humanOccupiedSector = sec.AssociatedBomb;
                    }
                }
            }
        }

        int targetParticipants = Math.Clamp(freezeBots.Count, 2, 5);
        string snapHash = CtHashUtil.Sha256Hex($"ct|r{roundId}|{mapId}|{tick}|{freezeBots.Count}|{humanOccupiedSector ?? "none"}|{mappedIntent?.ToString() ?? "default"}");
        var plan = _positioningV4CtCoordinator.Planner.BuildFreezeTimePlan(
            roundId, mapId, snapHash, freezeBots, candidateSpots, _positioningV4CtCoordinator.Flags,
            targetParticipants: targetParticipants, forcedIntent: mappedIntent, nav: nav,
            enforceCertifiedActiveScope: true, humanOccupiedSector: humanOccupiedSector);

        if (plan == null)
        {
            _v4AuthorityAudit.RecordStage("CandidateGenerated", now, tick, roundId, "CT", -1, "", false,
                $"NoValidCtFullTeamPlan(bots={freezeBots.Count},candidateSpots={candidateSpots.Count})",
                "PositioningV4CtFullTeamPlanner");
            Console.WriteLine($"[V4_CT_PLAN_NULL] round={roundId} bots={freezeBots.Count} candidateSpots={candidateSpots.Count}");
            return;
        }

        _v4AuthorityAudit.RecordStage("CandidateGenerated", now, tick, roundId, "CT", -1, plan.CtTeamPlanId, true,
            $"Intent={plan.Intent} dist={plan.CountA}A-{plan.CountMid}M-{plan.CountB}B members={plan.Members.Count}",
            "PositioningV4CtFullTeamPlanner");
        _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "CT", -1, plan.CtTeamPlanId, true,
            $"Spots={string.Join(",", plan.Members.Select(m => m.TargetSpotId))}",
            "PositioningV4CtFullTeamPlanner");

        if (_positioningV4CtCoordinator.TryCommitFreezePlan(plan, tick, slot => CanAcquireExclusiveSlotOwner(slot, "V4_CT")))
        {
            _activeCtV4TacticName = !string.IsNullOrWhiteSpace(activeCtPlan?.TacticName)
                ? activeCtPlan!.TacticName
                : (!string.IsNullOrWhiteSpace(activeCtPlan?.SelectedTactic) ? activeCtPlan!.SelectedTactic : plan.Intent.ToString());
            _lastCtV4RotationRoundId = -1;
            _v4AuthorityAudit.RecordStage("PlanCommitted", now, tick, roundId, "CT", -1, plan.CtTeamPlanId, true,
                $"CommittedCT({plan.Members.Count}bots) igl={_activeCtV4TacticName} compat={compatReason} physical={_positioningV4CtCoordinator.Flags.IsCtPhysicalControlActive}",
                "PositioningV4CtFullTeamExecutionCoordinator");
            Console.WriteLine($"[V4_CT_PLAN_COMMITTED] round={roundId} intent={plan.Intent} igl={_activeCtV4TacticName} compat={compatReason} dist={plan.CountA}A-{plan.CountMid}M-{plan.CountB}B spots={string.Join(",", plan.Members.Select(m => m.TargetSpotId))}");
            if (plan.ComplementaryPairLogs != null)
            {
                foreach (var pairLog in plan.ComplementaryPairLogs)
                {
                    string line = $"[CT_COMPLEMENTARY_COVERAGE] round={roundId} {pairLog}";
                    Console.WriteLine(line);
                    _telemetryLogger?.LogEvent("CT_COMPLEMENTARY_COVERAGE", line);
                }
            }
            if (plan.IsShadowOnly || !_positioningV4CtCoordinator.Flags.IsCtPhysicalControlActive)
            {
                var shadowInfo = new CtInformationSnapshot(tick, 0.0, true, false, true, false, false, false, false, false, false, roundId % 2 == 0 ? "A" : "B", freezeBots.Count, false);
                var rot = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, shadowInfo, _positioningV4CtCoordinator.Flags.PositioningV4CtRotationEnabled);
                _positioningV4CtCoordinator.Telemetry?.RecordEvent("V4_CT_ROTATION_SHADOW_EVALUATED", roundId, tick, new { plan_id = plan.CtTeamPlanId, allowed = rot.Allowed, target_intent = rot.TargetIntent.ToString(), slots = rot.RotatingSlots, reason = rot.Reason });
                if (_positioningV4CtCoordinator.Telemetry != null) _positioningV4CtCoordinator.Telemetry.RotationShadowOrExecuted++;

                if (_positioningV4CtCoordinator.Flags.PositioningV4CtRetakeDefuseShadowEnabled)
                {
                    var plantInfo = shadowInfo with { PlantConfirmed = true };
                    var kits = freezeBots.ToDictionary(b => b.Slot, b => b.HasDefuseKit);
                    var retake = PositioningV4CtFullTeamPlanner.EvaluateRetakeDefuseShadow(plan, plantInfo, kits, 32.0);
                    if (retake != null)
                    {
                        _positioningV4CtCoordinator.Telemetry?.RecordEvent("V4_CT_RETAKE_DEFUSE_SHADOW_LOGGED", roundId, tick, new { plan_id = plan.CtTeamPlanId, mode = retake.Mode, intent = retake.ProposalIntent.ToString(), quorum = retake.QuorumCount, defuser_slot = retake.DefuserSlot, has_kit = retake.HasKit });
                        if (_positioningV4CtCoordinator.Telemetry != null) _positioningV4CtCoordinator.Telemetry.RetakeDefuseShadowEvents++;
                    }
                }
                return;
            }

            foreach (var m in plan.Members)
            {
                _locomotionDriver.ClearNavigation(m.Slot);
                var pb = Utilities.GetPlayerFromSlot(m.Slot)?.PlayerPawn.Value?.Bot;
                if (pb != null) pb.IsStopping = false;
            }
        }
    }

    private void UpdatePositioningV4CtFullTeamTick(IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        if (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.IsActive)
            return;
        if (!_positioningV4CtCoordinator.Flags.IsCtPhysicalControlActive)
            return;

        var plan = _positioningV4CtCoordinator.ActivePlan;
        if (plan == null) return;

        int tick = Server.TickCount;
        int roundId = plan.RoundId;

        // TAC-06 / CT-D3: Rotação ativa CT V4 diante de pressão exclusiva confirmada
        // (sem sobreposição A/B dentro da janela anti-fake de Tuning.FakeAntiRotateWindowSeconds).
        // Throttle 32 ticks, debounce por round e zero-alloc nos ticks sem rotação.
        if (tick % 32 == 0 &&
            _lastCtV4RotationRoundId != roundId &&
            !_isBombPlanted &&
            _ctController != null &&
            _positioningV4CtCoordinator.Flags.PositioningV4CtRotationEnabled)
        {
            float nowRot = Server.CurrentTime;
            if (_ctController.TryGetExclusivePressureSite(nowRot, out string pressureSite, out float pressureAge) &&
                pressureAge <= 6.0f)
            {
                var liveInfo = new CtInformationSnapshot(
                    tick, pressureAge * 1000.0,
                    Confirmed: true, EnemyVisible: false, Contact: true, Damage: false,
                    CriticalSound: true, C4Spotted: false, C4Dropped: false,
                    PlantStarted: false, PlantConfirmed: false,
                    SuspectedSite: pressureSite,
                    AliveCtCount: _positioningV4CtCoordinator.ActiveLeaseCount,
                    SiteLost: false);
                var rot = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, liveInfo, rotationFlagEnabled: true);
                if (rot.Allowed && rot.RotatingSlots.Count > 0)
                {
                    if (_positioningV4CtCoordinator.ReleaseSlotsForAuthorizedRotation(rot.RotatingSlots, tick, pressureSite, rot.Reason))
                    {
                        _lastCtV4RotationRoundId = roundId;
                        string rotCancelReason = $"AUTHORIZED_ROTATION_{pressureSite}";
                        string rotSuccessor = $"CtDefense_Rotate_{pressureSite}";
                        var usedRotSpotIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int ri = 0; ri < rot.RotatingSlots.Count; ri++)
                        {
                            int rSlot = rot.RotatingSlots[ri];
                            _v4AuthorityAudit.RecordTerminalOutcome("CT", roundId, rSlot, plan.CtTeamPlanId, "Superseded", rotCancelReason, rotSuccessor, nowRot, tick, "PositioningV4CtFullTeamExecutionCoordinator");
                            _locomotionDriver.ClearNavigation(rSlot);
                            var rb = Utilities.GetPlayerFromSlot(rSlot);
                            if (rb != null && rb.IsValid) rb.HasBeenControlledByPlayerThisRound = false;
                            var rpb = rb?.PlayerPawn.Value?.Bot;
                            if (rpb != null)
                            {
                                rpb.IsStopping = false;
                                rpb.SafeTime = 0.0f;
                            }
                            RestoreCanaryBotToUtilityAi(rb, roundId, tick, $"V4_CT_{rotCancelReason}");
                            if (rb != null && rb.IsValid && rb.PawnIsAlive)
                            {
                                var rotSpot = CtDefenseController.ResolveReinforceSpotForSite(_mapProfileManager, pressureSite, usedRotSpotIds);
                                if (rotSpot != null)
                                {
                                    usedRotSpotIds.Add(rotSpot.Id);
                                    _ctController?.SyncRotatedSlotOrder(rb, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), pressureSite, rotSpot, rotCancelReason);
                                    _locomotionDriver.NavigateToSpot(rb, rotSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                                }
                            }
                        }
                        Console.WriteLine($"[V4_CT_ROTATION_EXECUTED] round={roundId} site={pressureSite} slots={string.Join(",", rot.RotatingSlots)} reason={rot.Reason}");
                    }
                }
            }
        }

        _v4CtMemberSlotsTickBuffer.Clear();
        for (int mi = 0; mi < plan.Members.Count; mi++)
            _v4CtMemberSlotsTickBuffer.Add(plan.Members[mi].Slot);
        var nav = NavMeshGraph.Default;

        for (int mIdx = 0; mIdx < _v4CtMemberSlotsTickBuffer.Count; mIdx++)
        {
            int slot = _v4CtMemberSlotsTickBuffer[mIdx];
            if (!_positioningV4CtCoordinator.IsActive) break;
            if (!_positioningV4CtCoordinator.IsSlotControlledByCtV4(slot)) continue;

            // AUTH-05: checa morte/invalidez/bomba ANTES de pular slot por tarefa de utilitária ativa.
            var bot = Utilities.GetPlayerFromSlot(slot);
            bool controllerValid = bot != null && bot.IsValid;
            var pawn = controllerValid ? bot!.PlayerPawn.Value : null;
            var pos = pawn?.AbsOrigin;

            // 1. Morte confirmada (controller válido + PawnIsAlive == false): remoção atômica individual + avaliação de quorum
            if (controllerValid && !bot!.PawnIsAlive)
            {
                var dec = _positioningV4CtCoordinator.HandleConfirmedMemberLoss(
                    slot, tick, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, _isBombPlanted);
                RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, "MEMBER_DEAD_CONFIRMED", planSnapshot: plan);
                if (dec is CtDegradedPolicyDecision.CANCEL_FULL_TEAM or CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
                {
                    RestoreCtV4TeamToUtilityAi(_v4CtMemberSlotsTickBuffer.ToArray(), roundId, tick, dec.ToString(), planSnapshot: plan);
                    break;
                }
                continue;
            }

            // 2. Handle stale ou invalidez transitória: janela de revalidação (4 ticks = 62.5ms), nunca cancelamento imediato no 1º tick
            if (!controllerValid || pawn == null || pos == null)
            {
                var reval = _positioningV4CtCoordinator.ObserveTransientInvalidity(
                    slot, tick, controllerMatch: controllerValid, slotMatch: controllerValid && bot!.Slot == slot, pawnMatch: pawn != null);
                if (reval == CtRevalidationResult.PENDING_MEMBER_REVALIDATION)
                {
                    // Não emite comando de movimento ao slot pendente; preserva os 4 sobreviventes
                    continue;
                }

                var lossKind = reval == CtRevalidationResult.MEMBER_DISCONNECTED_CONFIRMED
                    ? CtMemberLossKind.MEMBER_DISCONNECTED_CONFIRMED
                    : CtMemberLossKind.MEMBER_INVALID_PERSISTENT;
                var dec = _positioningV4CtCoordinator.HandleConfirmedMemberLoss(slot, tick, lossKind, _isBombPlanted);
                RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, lossKind.ToString(), planSnapshot: plan);
                if (dec is CtDegradedPolicyDecision.CANCEL_FULL_TEAM or CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
                {
                    RestoreCtV4TeamToUtilityAi(_v4CtMemberSlotsTickBuffer.ToArray(), roundId, tick, dec.ToString(), planSnapshot: plan);
                    break;
                }
                continue;
            }

            if (_locomotionDriver.UtilityThrowCoordinator.IsSlotActive(slot) ||
                _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(slot)) continue;

            var vel = pawn.AbsVelocity;
            double speed2D = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
            int curNavAreaId = -1;
            if (nav != null)
            {
                var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.IsValid) curNavAreaId = proj.AreaId;
            }

            var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
            string weaponName = activeWp?.DesignerName ?? string.Empty;
            CCSPlayerController? immediateThreatPlayer = null;
            WorldAimPoint? immediateAimPoint = null;
            bool yieldToNativeCombat = false;
            bool nativeVisible = pawn.Bot?.IsEnemyVisible ?? false;
            if (!nativeVisible)
            {
                CombatThreatDetector.FindImmediateThreat(
                    bot!,
                    _locomotionDriver.PerceptionService,
                    _mapProfileManager,
                    Server.CurrentTime,
                    tick,
                    out immediateThreatPlayer,
                    out immediateAimPoint,
                    out yieldToNativeCombat,
                    preFetchedPlayers: preFetchedPlayers);
            }
            var (enemyVisible, shouldWriteLookAt) = EvaluateCtV4VisualThreatPreemption(
                nativeVisible,
                yieldToNativeCombat,
                immediateThreatPlayer != null,
                immediateAimPoint != null);
            bool tookDamage = _v4CtRecentHostileDamageBySlot.TryGetValue(slot, out float lastCtDmgAt) &&
                              (Server.CurrentTime - lastCtDmgAt) >= 0f &&
                              (Server.CurrentTime - lastCtDmgAt) <= CtV4RecentHostileDamageWindowSeconds;

            if (shouldWriteLookAt && pawn.Bot != null && immediateAimPoint != null)
            {
                _locomotionDriver.Arbitrator.ClearAntiFlashLookOverride(slot);
                pawn.Bot.SafeTime = 0.0f;
                if (MovementArbitrator.TrySanitizeLookAtTarget(
                        immediateAimPoint.Value.X,
                        immediateAimPoint.Value.Y,
                        immediateAimPoint.Value.Z,
                        pos.X, pos.Y, pos.Z,
                        nativeVisible,
                        out float sLookX, out float sLookY, out float sLookZ))
                {
                    _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
                    {
                        BotSlot = slot,
                        BotName = bot.PlayerName,
                        GameTick = tick,
                        CurrentTime = Server.CurrentTime,
                        Source = MovementIntentSource.EmergencyFallback,
                        Kind = MovementCommandKind.ReleaseHoldAndRepath,
                        Reason = "CT_V4_ImmediateThreatPreemption",
                        ExpiresAtTime = Server.CurrentTime + 0.15f,
                        IsStopping = false,
                        LookX = sLookX,
                        LookY = sLookY,
                        LookZ = sLookZ,
                        LookDuration = 0.45f,
                        LookTolerance = 6.0f,
                        ClearLookIfClose = false
                    });
                }
            }

            var cmd = _positioningV4CtCoordinator.EvaluateBotTick(
                slot, tick, pos.X, pos.Y, pos.Z, weaponName, true, enemyVisible, tookDamage, _isBombPlanted,
                currentNavAreaId: curNavAreaId, speed2D: speed2D);

            if (!cmd.V4Controlling)
            {
                if (cmd.Phase == CtExecutionPhase.PLAN_COMPLETED)
                {
                    AnchorCtTeamInCertifiedDefensiveSpots(plan, roundId, tick, _positioningV4CtCoordinator.LastCompletedSlots);
                    break;
                }
                if (_positioningV4CtCoordinator.IsActive)
                {
                    RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, cmd.Reason, planSnapshot: plan);
                    continue;
                }
                RestoreCtV4TeamToUtilityAi(_v4CtMemberSlotsTickBuffer.ToArray(), roundId, tick, cmd.Reason, planSnapshot: plan);
                break;
            }

            if (cmd.RequirePrimarySwitch)
            {
                _locomotionDriver.ForceEquipBestFirearm(bot!, "POSITIONING_V4_CT", authorizationChecked: true);
                if (PositioningV4WeaponPolicyController.IsKnife(weaponName))
                {
                    bool hasPrimary = pawn.WeaponServices?.MyWeapons != null && pawn.WeaponServices.MyWeapons
                        .Any(h => h.Value != null && h.Value.IsValid && CombatAdapter.IsPrimaryWeapon(h.Value.DesignerName ?? string.Empty));
                    bot!.ExecuteClientCommand(hasPrimary ? "slot1" : "slot2");
                }
            }

            PositioningV4CtMemberPlan? ctMember = null;
            for (int mi = 0; mi < plan.Members.Count; mi++)
            {
                if (plan.Members[mi].Slot == slot)
                {
                    ctMember = plan.Members[mi];
                    break;
                }
            }
            var ctSpot = ctMember != null ? _mapProfileManager?.GetSpotById(ctMember.TargetSpotId) : null;
            float finalDestX = ctSpot?.X ?? cmd.TargetX;
            float finalDestY = ctSpot?.Y ?? cmd.TargetY;
            float finalDestZ = ctSpot?.Z ?? cmd.TargetZ;
            float distToFinal2D = MathF.Sqrt((finalDestX - pos.X) * (finalDestX - pos.X) + (finalDestY - pos.Y) * (finalDestY - pos.Y));

            bool inRiskOrHold = cmd.Phase >= CtExecutionPhase.DEFENSIVE_STAGING;
            bool orderConsumed = false;
            if (cmd.HoldStop)
            {
                if (pawn.Bot != null)
                {
                    Telemetry.MovementWriteAudit.RecordIsStoppingWrite(slot, "POSITIONING_V4_CT_HOLDSTOP", true, authorized: true, path: "CsBotManagerPlugin.PositioningV4CtFullTeam");
                    pawn.Bot.IsStopping = true;
                    if (inRiskOrHold) pawn.Bot.SafeTime = 0.0f;
                    orderConsumed = true;
                }
                if (cmd.Phase >= CtExecutionPhase.DEFENSIVE_HOLD && ctSpot != null && !enemyVisible && !tookDamage)
                {
                    var (wLookX, wLookY, wLookZ) = MovementArbitrator.ComputeWatchLookPoint(
                        pos.X, pos.Y, pos.Z, ctSpot.Yaw, ctSpot.Pitch, 400.0f);
                    _locomotionDriver.Arbitrator.ApplyDefensiveWatchLookIfEligible(
                        slot, Server.CurrentTime, bot, wLookX, wLookY, wLookZ, lookDuration: 0.35f, lookTolerance: 6.0f);
                }
                if (!NativeCcsBotLocomotionBridge.IsFreezeTimeActive)
                {
                    var stopVelCt = new Vector(0f, 0f, pawn.AbsVelocity?.Z ?? 0f);
                    CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, null, stopVelCt, "PositioningV4CtFullTeam.ApplyIsolatedHoldStop");
                    pawn.Teleport(null, null, stopVelCt);
                }
            }
            else if (pawn.Bot != null)
            {
                Telemetry.MovementWriteAudit.RecordIsStoppingWrite(slot, "POSITIONING_V4_CT_MOVETO", false, authorized: true, path: "CsBotManagerPlugin.PositioningV4CtFullTeam");
                pawn.Bot.IsStopping = false;
                NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                    bot!, pawn.Bot, bot!.Slot, tick,
                    cmd.TargetX, cmd.TargetY, cmd.TargetZ,
                    forceRepath: false,
                    isolateExternalBotState: true,
                    applyStepUpJumpImpulse: false,
                    useInternalNavSteerFallback: cmd.UseInternalNavSteerFallback,
                    isFinalApproachTarget: distToFinal2D <= 120.0f);
                if (inRiskOrHold) pawn.Bot.SafeTime = 0.0f;
                orderConsumed = true;
            }
            _v4AuthorityAudit.RegisterOrderPublishedAndObserveMovement(
                Server.CurrentTime, tick, roundId, "CT", slot, plan.CtTeamPlanId,
                "PositioningV4CtFullTeamExecutionCoordinator", pos.X, pos.Y,
                orderConsumed, cmd.HoldStop ? $"HoldStop:{cmd.Phase}" : $"MoveTo:{cmd.Phase}",
                tacticName: _activeCtV4TacticName);
            _decisionTraceAudit?.Record(
                roundId, tick, Server.CurrentTime, slot, "CT", false,
                CsBotManager.Telemetry.DecisionTraceStage.INTENT,
                CsBotManager.Telemetry.DecisionTraceSubsystem.POSITIONING_V4_CT,
                plan.CtTeamPlanId, "PositioningV4_CT", "PositioningV4_CT", "V4_CT",
                cmd.HoldStop ? $"HoldStop:{cmd.Phase}" : $"MoveTo:{cmd.Phase}",
                orderConsumed ? "CONSUMED" : "HOLD_OR_SUPPRESSED",
                _activeCtV4TacticName, dedupByTransition: true);
            if (ctMember != null)
            {
                float yawRef = ctSpot != null ? ctSpot.Yaw : (float)ctMember.WatchIntent.ExpectedWatchYaw;
                float pitchRef = ctSpot?.Pitch ?? 0f;
                // CT-01: usa exatamente a mesma projeção (pos + cosPitch * 400u) de MovementArbitrator.ComputeWatchLookPoint.
                var (wLx, wLy, _) = MovementArbitrator.ComputeWatchLookPoint(pos.X, pos.Y, pos.Z, yawRef, pitchRef, 400.0f);
                float? lookX = wLx;
                float? lookY = wLy;

                var ctTel = _positioningV4CtCoordinator?.Telemetry;
                if (ctTel != null && ctMember.Role == CtRoleType.WINDOW_CONTROL)
                {
                    ctTel.WindowControlTicksObserved++;
                    bool facing = false;
                    if (lookX.HasValue && lookY.HasValue && pawn.EyeAngles != null)
                    {
                        float dxLook = lookX.Value - pos.X;
                        float dyLook = lookY.Value - pos.Y;
                        if (dxLook * dxLook + dyLook * dyLook >= 16f)
                        {
                            float desiredYaw = MathF.Atan2(dyLook, dxLook) * (180f / MathF.PI);
                            float yawDiff = (desiredYaw - pawn.EyeAngles.Y) % 360f;
                            if (yawDiff > 180f) yawDiff -= 360f;
                            if (yawDiff < -180f) yawDiff += 360f;
                            facing = MathF.Abs(yawDiff) <= PositioningV4AuthorityAuditLogger.FacingSectorMaxYawErrorDeg;
                        }
                    }
                    if (facing)
                    {
                        ctTel.WindowControlFacingTicks++;
                        if (cmd.HoldStop && cmd.Phase >= CtExecutionPhase.DEFENSIVE_HOLD)
                            ctTel.WindowControlHoldTicks++;
                    }
                }

                _v4AuthorityAudit.ObservePhysicalProgressionAndOrientation(
                    Server.CurrentTime, tick, roundId, "CT", slot, plan.CtTeamPlanId,
                    "PositioningV4CtFullTeamExecutionCoordinator", 1, ctMember.Role.ToString(),
                    ctMember.TargetSpotId, ctSpot?.Sector ?? ctMember.TargetSector,
                    pos.X, pos.Y, pos.Z, pawn.EyeAngles?.Y ?? 0f,
                    finalDestX, finalDestY, finalDestZ,
                    lookX, lookY,
                    executorArrived: cmd.Phase >= CtExecutionPhase.DEFENSIVE_HOLD);
            }
        }
    }

    private void AnchorCtTeamInCertifiedDefensiveSpots(
        PositioningV4CtFullTeamPlan plan,
        int roundId,
        int tick,
        IReadOnlyList<int> completedSlots)
    {
        if (completedSlots == null || completedSlots.Count == 0) return;
        float now = Server.CurrentTime;
        for (int ci = 0; ci < completedSlots.Count; ci++)
        {
            int cSlot = completedSlots[ci];
            PositioningV4CtMemberPlan? m = null;
            for (int mi = 0; mi < plan.Members.Count; mi++)
            {
                if (plan.Members[mi].Slot == cSlot) { m = plan.Members[mi]; break; }
            }
            if (m == null) continue;

            _v4AuthorityAudit.RecordTerminalOutcome("CT", roundId, m.Slot, plan.CtTeamPlanId, "Held", "PLAN_COMPLETED_ANCHORED", "UtilityAI_DefensiveHold", now, tick, "PositioningV4CtFullTeamExecutionCoordinator");
            var b = Utilities.GetPlayerFromSlot(m.Slot);
            if (b == null || !b.IsValid || !b.PawnIsAlive) continue;
            b.HasBeenControlledByPlayerThisRound = false;
            var pb = b.PlayerPawn.Value?.Bot;
            if (pb != null)
            {
                pb.IsStopping = false;
                pb.SafeTime = 0.0f;
            }
            var spot = _mapProfileManager?.GetSpotById(m.TargetSpotId);
            if (spot != null)
            {
                _locomotionDriver.NavigateToSpot(b, spot, hurry: false, EngagementStance.PASSIVE_HOLD, isCertifiedCtDefensiveHandoff: true);
                var origin = b.PlayerPawn.Value?.AbsOrigin;
                if (origin != null)
                {
                    float dx = origin.X - spot.X;
                    float dy = origin.Y - spot.Y;
                    if (MathF.Sqrt(dx * dx + dy * dy) <= PositioningV4AuthorityAuditLogger.ArrivalThresholdUnits2D)
                    {
                        _locomotionDriver.HoldPosition(b, duration: 55.0f, crouch: false);
                    }
                }
            }
            else
            {
                RestoreCanaryBotToUtilityAi(b, roundId, tick, "V4_CT_PLAN_COMPLETED_NO_SPOT");
            }
        }
    }

    private void RestoreCtV4TeamToUtilityAi(
        int[] slots,
        int roundId,
        int tick,
        string reason,
        string? overridePlanId = null,
        PositioningV4CtFullTeamPlan? planSnapshot = null)
    {
        var refPlan = planSnapshot ?? _positioningV4CtCoordinator?.ActivePlan;
        string planId = !string.IsNullOrEmpty(overridePlanId)
            ? overridePlanId
            : (refPlan?.CtTeamPlanId ?? string.Empty);
        bool isCombatInterruption =
            reason.Contains("ENEMY_VISIBLE", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("DAMAGE", StringComparison.OrdinalIgnoreCase) ||
            reason.Contains("COMBAT_PREEMPTION", StringComparison.OrdinalIgnoreCase);
        bool preserveAssignedSpot =
            !_isBombPlanted &&
            (isCombatInterruption ||
             reason.Contains("FALLBACK_SURVIVORS", StringComparison.OrdinalIgnoreCase));
        float now = Server.CurrentTime;
        foreach (int s in slots)
        {
            if (!string.IsNullOrEmpty(planId))
            {
                string term = reason.Contains("COMPLETED", StringComparison.OrdinalIgnoreCase) ? "Held"
                    : reason.Contains("DEAD", StringComparison.OrdinalIgnoreCase) ? "MemberLost"
                    : reason.Contains("DISCONNECTED", StringComparison.OrdinalIgnoreCase) ? "MemberLost"
                    : "Cancelled";
                _v4AuthorityAudit.RecordTerminalOutcome("CT", roundId, s, planId, term, reason, "UtilityAI_NavMesh", now, tick, "PositioningV4CtFullTeamExecutionCoordinator");
            }
            _locomotionDriver.ClearNavigation(s);
            var b = Utilities.GetPlayerFromSlot(s);
            if (b != null && b.IsValid) b.HasBeenControlledByPlayerThisRound = false;
            var pb = b?.PlayerPawn.Value?.Bot;
            if (pb != null)
            {
                pb.IsStopping = false;
                pb.SafeTime = 0.0f;
            }
            RestoreCanaryBotToUtilityAi(b, roundId, tick, $"V4_CT_{reason}", suppressStagingRedirect: isCombatInterruption);
            if (preserveAssignedSpot && refPlan != null && b != null && b.IsValid && b.PawnIsAlive)
            {
                PositioningV4CtMemberPlan? m = null;
                for (int mi = 0; mi < refPlan.Members.Count; mi++)
                {
                    if (refPlan.Members[mi].Slot == s) { m = refPlan.Members[mi]; break; }
                }
                var assignedSpot = m != null ? _mapProfileManager?.GetSpotById(m.TargetSpotId) : null;
                if (assignedSpot != null)
                {
                    // P2 #3: registra o spot para retorno pos-combate (CT-D4 >= 2.0s livre) sem emitir MoveTo no mesmo tick do combate!
                    _locomotionDriver.RegisterAssignedCtDefensiveSpot(s, assignedSpot, EngagementStance.PASSIVE_HOLD, now, markCombatActiveNow: isCombatInterruption);
                }
            }
        }
    }
}
