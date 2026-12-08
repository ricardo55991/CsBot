using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;

namespace CsBotManager;

public partial class CsBotManagerPlugin
{
    private PositioningV4CtFullTeamExecutionCoordinator? _positioningV4CtCoordinator;
    private readonly HashSet<int> _v4CtHurtSlotsThisRound = new();

    internal bool IsCtV4ControllingSlot(int slot) =>
        _positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true;

    private void InitPositioningV4CtFullTeamCoordinator()
    {
        var flags = PositioningV4CtFeatureFlags.FromEnvironmentOrDefault();
        string logDir = Path.Combine(ModuleDirectory, "logs");
        _positioningV4CtCoordinator = new PositioningV4CtFullTeamExecutionCoordinator(flags, logDir);
    }

    private void TryStartPositioningV4CtFullTeamOnFreezeEnd(List<CCSPlayerController> ctBots)
    {
        if (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.Flags.IsCtFullTeamActive)
            return;

        _v4CtHurtSlotsThisRound.Clear();
        var profile = _mapProfileManager?.CurrentProfile;
        if (profile?.Spots == null) return;

        var nav = NavMeshGraph.Default;
        string mapId = Server.MapName ?? "de_mirage";
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;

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

        string snapHash = CtHashUtil.Sha256Hex($"ct|r{roundId}|{mapId}|{tick}|{freezeBots.Count}");
        var plan = _positioningV4CtCoordinator.Planner.BuildFreezeTimePlan(
            roundId, mapId, snapHash, freezeBots, candidateSpots, _positioningV4CtCoordinator.Flags,
            targetParticipants: 5, forcedIntent: null, nav: nav, enforceCertifiedActiveScope: true);

        if (plan == null)
        {
            Console.WriteLine($"[V4_CT_PLAN_NULL] round={roundId} bots={freezeBots.Count} candidateSpots={candidateSpots.Count}");
            return;
        }

        if (_positioningV4CtCoordinator.TryCommitFreezePlan(plan, tick))
        {
            Console.WriteLine($"[V4_CT_PLAN_COMMITTED] round={roundId} intent={plan.Intent} dist={plan.CountA}A-{plan.CountMid}M-{plan.CountB}B spots={string.Join(",", plan.Members.Select(m => m.TargetSpotId))}");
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

    private void UpdatePositioningV4CtFullTeamTick()
    {
        if (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.IsActive)
            return;
        if (!_positioningV4CtCoordinator.Flags.IsCtPhysicalControlActive)
            return;

        var plan = _positioningV4CtCoordinator.ActivePlan;
        if (plan == null) return;

        int tick = Server.TickCount;
        int roundId = plan.RoundId;
        var memberSlots = plan.Members.Select(m => m.Slot).ToArray();
        var nav = NavMeshGraph.Default;

        foreach (int slot in memberSlots)
        {
            if (!_positioningV4CtCoordinator.IsActive) break;
            if (!_positioningV4CtCoordinator.IsSlotControlledByCtV4(slot)) continue;

            var bot = Utilities.GetPlayerFromSlot(slot);
            bool controllerValid = bot != null && bot.IsValid;
            var pawn = controllerValid ? bot!.PlayerPawn.Value : null;
            var pos = pawn?.AbsOrigin;

            // 1. Morte confirmada (controller válido + PawnIsAlive == false): remoção atômica individual + avaliação de quorum
            if (controllerValid && !bot!.PawnIsAlive)
            {
                var dec = _positioningV4CtCoordinator.HandleConfirmedMemberLoss(
                    slot, tick, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, _isBombPlanted);
                RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, "MEMBER_DEAD_CONFIRMED");
                if (dec is CtDegradedPolicyDecision.CANCEL_FULL_TEAM or CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
                {
                    RestoreCtV4TeamToUtilityAi(memberSlots, roundId, tick, dec.ToString());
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
                RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, lossKind.ToString());
                if (dec is CtDegradedPolicyDecision.CANCEL_FULL_TEAM or CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
                {
                    RestoreCtV4TeamToUtilityAi(memberSlots, roundId, tick, dec.ToString());
                    break;
                }
                continue;
            }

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
            Vector? immediateThreatPos = null;
            bool nativeVisible = pawn.Bot?.IsEnemyVisible ?? false;
            bool enemyVisible = nativeVisible || CombatThreatDetector.FindImmediateThreat(bot!, out _, out immediateThreatPos);
            bool tookDamage = _v4CtHurtSlotsThisRound.Contains(slot);

            if (enemyVisible && !nativeVisible && pawn.Bot != null && immediateThreatPos != null)
            {
                pawn.Bot.SafeTime = 0.0f;
                pawn.Bot.IsStopping = false;
                pawn.Bot.LookAtSpot[0] = immediateThreatPos.X;
                pawn.Bot.LookAtSpot[1] = immediateThreatPos.Y;
                pawn.Bot.LookAtSpot[2] = immediateThreatPos.Z;
                pawn.Bot.LookAtSpotDuration = 0.45f;
                pawn.Bot.LookAtSpotTimestamp = Server.CurrentTime;
                pawn.Bot.LookAtSpotAngleTolerance = 6.0f;
            }

            var cmd = _positioningV4CtCoordinator.EvaluateBotTick(
                slot, tick, pos.X, pos.Y, pos.Z, weaponName, true, enemyVisible, tookDamage, _isBombPlanted,
                currentNavAreaId: curNavAreaId, speed2D: speed2D);

            if (!cmd.V4Controlling)
            {
                if (cmd.Phase == CtExecutionPhase.PLAN_COMPLETED)
                {
                    AnchorCtTeamInCertifiedDefensiveSpots(plan, roundId, tick);
                    break;
                }
                if (_positioningV4CtCoordinator.IsActive)
                {
                    RestoreCtV4TeamToUtilityAi(new[] { slot }, roundId, tick, cmd.Reason);
                    continue;
                }
                RestoreCtV4TeamToUtilityAi(memberSlots, roundId, tick, cmd.Reason);
                break;
            }

            if (cmd.RequirePrimarySwitch)
            {
                _locomotionDriver.ForceEquipBestFirearm(bot!);
                if (PositioningV4WeaponPolicyController.IsKnife(weaponName))
                {
                    bool hasPrimary = pawn.WeaponServices?.MyWeapons != null && pawn.WeaponServices.MyWeapons
                        .Any(h => h.Value != null && h.Value.IsValid && CombatAdapter.IsPrimaryWeapon(h.Value.DesignerName ?? string.Empty));
                    bot!.ExecuteClientCommand(hasPrimary ? "slot1" : "slot2");
                }
            }

            bool inRiskOrHold = cmd.Phase >= CtExecutionPhase.DEFENSIVE_STAGING;
            if (cmd.HoldStop)
            {
                if (pawn.Bot != null)
                {
                    pawn.Bot.IsStopping = true;
                    if (inRiskOrHold) pawn.Bot.SafeTime = 0.0f;
                }
                pawn.Teleport(null, null, new Vector(0f, 0f, pawn.AbsVelocity?.Z ?? 0f));
            }
            else if (pawn.Bot != null)
            {
                pawn.Bot.IsStopping = false;
                NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                    bot!, pawn.Bot, bot!.Slot, tick,
                    cmd.TargetX, cmd.TargetY, cmd.TargetZ,
                    forceRepath: false,
                    isolateExternalBotState: true,
                    applyStepUpJumpImpulse: false,
                    useInternalNavSteerFallback: cmd.UseInternalNavSteerFallback);
                if (inRiskOrHold) pawn.Bot.SafeTime = 0.0f;
            }
        }
    }

    private void AnchorCtTeamInCertifiedDefensiveSpots(PositioningV4CtFullTeamPlan plan, int roundId, int tick)
    {
        foreach (var m in plan.Members)
        {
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
                _locomotionDriver.NavigateToSpot(b, spot, hurry: false, EngagementStance.PASSIVE_HOLD);
                _locomotionDriver.HoldPosition(b, duration: 55.0f, crouch: false);
            }
            else
            {
                RestoreCanaryBotToUtilityAi(b, roundId, tick, "V4_CT_PLAN_COMPLETED_NO_SPOT");
            }
        }
    }

    private void RestoreCtV4TeamToUtilityAi(int[] slots, int roundId, int tick, string reason)
    {
        foreach (int s in slots)
        {
            _locomotionDriver.ClearNavigation(s);
            var b = Utilities.GetPlayerFromSlot(s);
            if (b != null && b.IsValid) b.HasBeenControlledByPlayerThisRound = false;
            var pb = b?.PlayerPawn.Value?.Bot;
            if (pb != null)
            {
                pb.IsStopping = false;
                pb.SafeTime = 0.0f;
            }
            RestoreCanaryBotToUtilityAi(b, roundId, tick, $"V4_CT_{reason}");
        }
    }
}
