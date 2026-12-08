using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CsBotManager.PositioningV4.TrFullTeam;

/// <summary>
/// Planejador e coordenador baseline de 5 bots TR para o Stage 3 (Macrofase B).
/// Preserva integralmente o Stage 1 (PositioningV4TeamPlanner 2-bot) sem modifica-lo.
/// Suporta TR_EXECUTE_A_BASELINE e TR_EXECUTE_B_BASELINE com 5 papeis explicitos,
/// fila deterministica de egress, protecao do bomb carrier, plant/pos-plant e member loss.
/// </summary>
public sealed class PositioningV4TrFullTeamPlanner
{
    public const string CertifiedMapId = "de_mirage";
    public const double DefaultExecutionTimeoutS = 45.0;

    private static string Sha256Hex(string raw)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public TrFullTeamPlan? BuildFreezeTimePlan(
        int roundId,
        string mapId,
        string snapshotHash,
        IReadOnlyList<TrFreezeBotInput> trBots,
        PositioningV4TrFullTeamFeatureFlags flags,
        TrExecutionIntent? forcedIntent = null)
    {
        if (!flags.IsTrFullTeamActive) return null;
        if (!string.Equals(mapId, CertifiedMapId, StringComparison.OrdinalIgnoreCase)) return null;
        if (trBots == null) return null;

        var alive = trBots.Where(b => b.IsAlive).OrderBy(b => b.Slot).ToList();
        if (alive.Count < 5) return null;

        var selected = alive.Take(5).ToList();
        var intent = forcedIntent ?? (roundId % 2 == 1 ? TrExecutionIntent.TR_EXECUTE_A_BASELINE : TrExecutionIntent.TR_EXECUTE_B_BASELINE);
        string site = intent == TrExecutionIntent.TR_EXECUTE_A_BASELINE ? "A" : "B";

        // Identify explicit bomb carrier (prefer bot carrying C4; otherwise deterministic 4th slot)
        var carrierBot = selected.FirstOrDefault(b => b.HasC4) ?? selected[3];
        var nonCarriers = selected.Where(b => b.Slot != carrierBot.Slot).OrderBy(b => b.Slot).ToList();

        // Assign the 5 mandatory roles deterministically
        var roleBySlot = new Dictionary<int, TrFullTeamRole>
        {
            [nonCarriers[0].Slot] = TrFullTeamRole.TR_ENTRY_1,
            [nonCarriers[1].Slot] = TrFullTeamRole.TR_ENTRY_2,
            [nonCarriers[2].Slot] = TrFullTeamRole.TR_SUPPORT,
            [carrierBot.Slot] = TrFullTeamRole.TR_BOMB_CARRIER,
            [nonCarriers[3].Slot] = TrFullTeamRole.TR_LURK_OR_MAP_CONTROL,
        };

        int entry1Slot = nonCarriers[0].Slot;
        int entry2Slot = nonCarriers[1].Slot;
        int supportSlot = nonCarriers[2].Slot;

        // Real de_mirage.json coordinates for Execute A and Execute B
        var plantSpotId = site == "A" ? "a_default_plant_headshot" : "b_site_default_plant_box";
        var plantPoint = site == "A"
            ? new TrWaypoint("A_DEFAULT_PLANT", -632.7f, -2183.1f, -180.0f, 36.2f)
            : new TrWaypoint("B_DEFAULT_PLANT", -1956.5f, 311.6f, -160.0f, 92.2f);

        var members = new List<TrMemberPlan>(5);
        foreach (var bot in selected)
        {
            var role = roleBySlot[bot.Slot];
            var (queueIdx, delayTicks, minSpacing, tradePartner, stgId, stgPt, ctrlId, ctrlPt, ppId, ppPt, watch, fbId, fbPt) =
                BuildRoleGeometry(site, role, entry1Slot, entry2Slot, supportSlot, carrierBot.Slot);

            string mHash = Sha256Hex($"{roundId}|{mapId}|{intent}|{bot.Slot}|{role}|{stgId}|{ctrlId}|{ppId}|{snapshotHash}");
            members.Add(new TrMemberPlan(
                Slot: bot.Slot,
                Role: role,
                DepartureQueueIndex: queueIdx,
                DepartureDelayTicks: delayTicks,
                IsBombCarrier: role == TrFullTeamRole.TR_BOMB_CARRIER,
                MinSpacingU: minSpacing,
                TradePartnerSlot: tradePartner,
                StagingSpotId: stgId,
                StagingPoint: stgPt,
                EntryOrControlSpotId: ctrlId,
                EntryOrControlPoint: ctrlPt,
                PostPlantSpotId: ppId,
                PostPlantPoint: ppPt,
                PostPlantWatchIntent: watch,
                FallbackSpotId: fbId,
                FallbackPoint: fbPt,
                MemberPlanHash: mHash));
        }

        members.Sort((a, b) => a.DepartureQueueIndex.CompareTo(b.DepartureQueueIndex));
        string planHash = Sha256Hex(string.Join("|", members.Select(m => m.MemberPlanHash)) + $"|{intent}|{site}|{plantSpotId}");

        return new TrFullTeamPlan(
            PlanId: $"tr5_r{roundId}_{site}_{planHash[..8]}",
            PlanHash: planHash,
            RoundId: roundId,
            MapId: CertifiedMapId,
            Intent: intent,
            TargetBombsite: site,
            BombCarrierSlot: carrierBot.Slot,
            PlantTargetSpotId: plantSpotId,
            PlantTargetPoint: plantPoint,
            Members: members,
            MaxExecutionTimeoutSeconds: DefaultExecutionTimeoutS);
    }

    private static (
        int QueueIdx, int DelayTicks, float MinSpacingU, int? TradePartner,
        string StgId, TrWaypoint StgPt,
        string CtrlId, TrWaypoint CtrlPt,
        string PpId, TrWaypoint PpPt,
        TrWatchIntent Watch,
        string FbId, TrWaypoint FbPt)
        BuildRoleGeometry(string site, TrFullTeamRole role, int entry1Slot, int entry2Slot, int supportSlot, int carrierSlot)
    {
        if (site == "A")
        {
            var fbA = new TrWaypoint("TR_A_RAMP_FALLBACK", 320.0f, -1590.0f, -168.0f, -155.0f);
            return role switch
            {
                TrFullTeamRole.TR_ENTRY_1 => (
                    0, 0, 95f, entry2Slot,
                    "tr_a_ramp_staging_wait", new TrWaypoint("A_RAMP_STG", 320.0f, -1590.0f, -168.0f, -155.0f),
                    "a_tetris_corner_ramp_palace", new TrWaypoint("A_TETRIS_ENTRY", -305.7f, -1606.7f, -168.0f, 2.8f),
                    "a_firebox_ninja_hold", new TrWaypoint("A_FIREBOX_PP", -381.5f, -2395.0f, -164.0f, 102.6f),
                    new TrWatchIntent("a_firebox_ninja_hold", "A", 102.6f, 65f, "A_CT_SPAWN_AND_JUNGLE", true),
                    "tr_a_ramp_staging_wait", fbA),

                TrFullTeamRole.TR_ENTRY_2 => (
                    1, 16, 110f, entry1Slot,
                    "tr_a_ramp_staging_wait", new TrWaypoint("A_RAMP_STG_2", 375.0f, -1560.0f, -168.0f, -155.0f),
                    "a_tetris_top_control", new TrWaypoint("A_SITE_CTRL", -203.5f, -1600.8f, -54.0f, 163.6f),
                    "a_triple_box_hold", new TrWaypoint("A_TRIPLE_PP", -660.9f, -2198.9f, -180.0f, 36.2f),
                    new TrWatchIntent("a_triple_box_hold", "A", 36.2f, 65f, "A_STAIRS_AND_CONNECTOR", true),
                    "tr_a_ramp_staging_wait", fbA),

                TrFullTeamRole.TR_SUPPORT => (
                    2, 32, 120f, carrierSlot,
                    "a_palace_deep_room", new TrWaypoint("A_PALACE_STG", 90.0f, -2244.6f, -40.0f, 142.5f),
                    "a_palace_balcony_tr", new TrWaypoint("A_PALACE_CTRL", -99.6f, -2138.1f, -168.0f, 141.0f),
                    "a_palace_balcony_tr", new TrWaypoint("A_PALACE_PP", -99.6f, -2138.1f, -168.0f, 141.0f),
                    new TrWatchIntent("a_palace_balcony_tr", "A", 141.0f, 60f, "A_DEFAULT_PLANT_COVER", true),
                    "a_palace_deep_room", new TrWaypoint("A_PALACE_FB", 90.0f, -2244.6f, -40.0f, 142.5f)),

                TrFullTeamRole.TR_BOMB_CARRIER => (
                    3, 48, 125f, supportSlot,
                    "tr_a_ramp_staging_wait", new TrWaypoint("A_CARRIER_STG", 420.0f, -1530.0f, -168.0f, -155.0f),
                    "a_default_plant_headshot", new TrWaypoint("A_PLANT_PT", -632.7f, -2183.1f, -180.0f, 36.2f),
                    "a_shadow_under_palace", new TrWaypoint("A_SHADOW_PP", -219.0f, -2154.3f, -170.7f, 60.8f),
                    new TrWatchIntent("a_shadow_under_palace", "A", 60.8f, 65f, "A_SITE_CROSSFIRE_CT", true),
                    "tr_a_ramp_staging_wait", fbA),

                _ => ( // TR_LURK_OR_MAP_CONTROL
                    4, 24, 140f, null,
                    "mid_top_mid_boxes", new TrWaypoint("MID_LURK_STG", 368.0f, -223.0f, -167.7f, -162.4f),
                    "mid_top_mid_boxes", new TrWaypoint("MID_LURK_CTRL", 368.0f, -223.0f, -167.7f, -162.4f),
                    "mid_connector_bottom", new TrWaypoint("MID_CONN_PP", -576.2f, -1082.4f, -168.0f, 100.5f),
                    new TrWatchIntent("mid_connector_bottom", "Mid", 100.5f, 55f, "CT_ROTATION_CUT_MID", true),
                    "mid_top_mid_boxes", new TrWaypoint("MID_LURK_FB", 368.0f, -223.0f, -167.7f, -162.4f)),
            };
        }

        // Execute B baseline
        var fbB = new TrWaypoint("TR_B_APPS_FALLBACK", -764.4f, 522.1f, -77.0f, 161.9f);
        return role switch
        {
            TrFullTeamRole.TR_ENTRY_1 => (
                0, 0, 95f, entry2Slot,
                "tr_b_apps_kitchen_control", new TrWaypoint("B_APPS_STG_1", -1111.7f, 687.0f, -80.0f, 178.2f),
                "tr_b_forest_hold_market", new TrWaypoint("B_FOREST_ENTRY", -2582.9f, 442.1f, -167.9f, -36.6f),
                "tr_b_forest_hold_market", new TrWaypoint("B_FOREST_PP", -2582.9f, 442.1f, -167.9f, -36.6f),
                new TrWatchIntent("tr_b_forest_hold_market", "B", -36.6f, 65f, "MARKET_DOOR_AND_WINDOW", true),
                "tr_b_apps_house_staging", fbB),

            TrFullTeamRole.TR_ENTRY_2 => (
                1, 16, 110f, entry1Slot,
                "tr_b_apps_house_staging", new TrWaypoint("B_APPS_STG_2", -764.4f, 522.1f, -77.0f, 161.9f),
                "b_short_pillar_hold_apps", new TrWaypoint("B_SHORT_CTRL", -1463.8f, 179.5f, -167.0f, 123.7f),
                "b_short_pillar_bomb_control", new TrWaypoint("B_SHORT_PP", -1393.0f, 248.6f, -168.0f, 174.5f),
                new TrWatchIntent("b_short_pillar_bomb_control", "B", 174.5f, 65f, "B_SHORT_ARCHES_AND_SITE", true),
                "tr_b_apps_house_staging", fbB),

            TrFullTeamRole.TR_SUPPORT => (
                2, 32, 120f, carrierSlot,
                "tr_b_apps_house_staging", new TrWaypoint("B_APPS_STG_3", -710.0f, 522.0f, -77.0f, 161.9f),
                "tr_b_tapete_window_market_awp", new TrWaypoint("B_WIN_SUP", -1590.2f, 708.2f, -48.0f, -108.3f),
                "tr_b_tapete_window_market_awp", new TrWaypoint("B_WIN_PP", -1590.2f, 708.2f, -48.0f, -108.3f),
                new TrWatchIntent("tr_b_tapete_window_market_awp", "B", -108.3f, 60f, "B_PLANT_COVER_AND_MARKET_WIN", true),
                "tr_b_apps_house_staging", fbB),

            TrFullTeamRole.TR_BOMB_CARRIER => (
                3, 48, 125f, supportSlot,
                "tr_b_apps_house_staging", new TrWaypoint("B_CARRIER_STG", -660.0f, 522.0f, -77.0f, 161.9f),
                "b_site_default_plant_box", new TrWaypoint("B_PLANT_PT", -1956.5f, 311.6f, -160.0f, 92.2f),
                "b_van_behind_bomb_hold", new TrWaypoint("B_VAN_PP", -2239.6f, 821.4f, -120.1f, -63.0f),
                new TrWatchIntent("b_van_behind_bomb_hold", "B", -63.0f, 65f, "B_DEFAULT_BOMB_CROSSFIRE", true),
                "tr_b_apps_house_staging", fbB),

            _ => ( // TR_LURK_OR_MAP_CONTROL
                4, 24, 140f, null,
                "mid_top_mid_boxes", new TrWaypoint("MID_LURK_STG_B", 368.0f, -223.0f, -167.7f, -162.4f),
                "mid_catwalk_short", new TrWaypoint("MID_CAT_CTRL", -902.8f, 191.2f, -172.8f, -64.8f),
                "mid_catwalk_short", new TrWaypoint("MID_CAT_PP", -902.8f, 191.2f, -172.8f, -64.8f),
                new TrWatchIntent("mid_catwalk_short", "Mid", -64.8f, 55f, "CT_ROTATION_CUT_SHORT_MID", true),
                "mid_top_mid_boxes", new TrWaypoint("MID_LURK_FB_B", 368.0f, -223.0f, -167.7f, -162.4f)),
        };
    }
}

public sealed class PositioningV4TrFullTeamCoordinator
{
    private readonly PositioningV4TrFullTeamFeatureFlags _flags;
    private readonly HashSet<int> _leasedSlots = new();
    private readonly HashSet<int> _deadSlots = new();
    private readonly Dictionary<int, TrExecutionPhase> _phaseBySlot = new();
    private readonly Dictionary<int, TrFullTeamRole> _roleBySlot = new();
    private readonly Dictionary<int, (float X, float Y, float Z)> _lastPosBySlot = new();

    public PositioningV4TrFullTeamPlanner Planner { get; } = new();
    public TrFullTeamPlan? ActivePlan { get; private set; }
    public TrBombStateSnapshot? BombState { get; private set; }
    public bool IsActive => ActivePlan != null && _leasedSlots.Count > 0;
    public int ActiveLeaseCount => _leasedSlots.Count;
    public int CommitStartTick { get; private set; } = -1;
    public int PlantStartCount { get; private set; }
    public int PlantInterruptCount { get; private set; }
    public int PlantCompletionCount { get; private set; }
    public int MemberLossCount { get; private set; }

    public PositioningV4TrFullTeamCoordinator(PositioningV4TrFullTeamFeatureFlags flags)
    {
        _flags = flags;
    }

    public bool IsSlotControlledByTrV4(int slot) => IsActive && _leasedSlots.Contains(slot) && !_deadSlots.Contains(slot);

    public bool TryCommitFreezePlan(TrFullTeamPlan plan, int tick, Func<int, bool>? externalOwnerCheck = null)
    {
        if (!_flags.IsTrFullTeamActive || plan == null || plan.Members.Count != 5) return false;
        OnRoundEndOrUnload(tick - 1, "PRE_COMMIT_CLEAN");

        var acquired = new List<int>(5);
        foreach (var m in plan.Members)
        {
            if (externalOwnerCheck != null && !externalOwnerCheck(m.Slot))
            {
                // Atomic rollback: zero residual leases
                OnRoundEndOrUnload(tick, "ATOMIC_COMMIT_ROLLBACK");
                return false;
            }
            if (!_leasedSlots.Add(m.Slot))
            {
                OnRoundEndOrUnload(tick, "DUPLICATE_SLOT_ROLLBACK");
                return false;
            }
            acquired.Add(m.Slot);
            _phaseBySlot[m.Slot] = TrExecutionPhase.SPAWN_EGRESS;
            _roleBySlot[m.Slot] = m.Role;
        }

        if (acquired.Count != 5)
        {
            OnRoundEndOrUnload(tick, "INCOMPLETE_LEASE_ROLLBACK");
            return false;
        }

        ActivePlan = plan;
        CommitStartTick = tick;
        BombState = new TrBombStateSnapshot(
            TrBombLifecycleState.CARRIED,
            plan.BombCarrierSlot,
            null,
            null,
            plan.PlantTargetPoint.X,
            plan.PlantTargetPoint.Y,
            plan.PlantTargetPoint.Z,
            tick);
        return true;
    }

    public bool TryStartPlant(int slot, string currentSite, float x, float y, float z, int tick, out string reason)
    {
        if (!IsActive || ActivePlan == null || BombState == null)
        {
            reason = "NO_ACTIVE_PLAN";
            return false;
        }
        if (!_leasedSlots.Contains(slot) || _deadSlots.Contains(slot))
        {
            reason = "SLOT_NOT_ALIVE_OR_UNLEASED";
            return false;
        }
        if (BombState.State == TrBombLifecycleState.PLANTED_A || BombState.State == TrBombLifecycleState.PLANTED_B)
        {
            reason = "BOMB_ALREADY_PLANTED";
            return false;
        }
        if (BombState.State == TrBombLifecycleState.PLANTING)
        {
            reason = BombState.PlantingSlot == slot ? "ALREADY_PLANTING_IDEMPOTENT" : "DUPLICATE_PLANT_BLOCKED";
            return false;
        }
        if (BombState.State != TrBombLifecycleState.CARRIED || BombState.CarrierSlot != slot)
        {
            reason = "NOT_BOMB_CARRIER";
            return false;
        }
        if (!string.Equals(currentSite, ActivePlan.TargetBombsite, StringComparison.OrdinalIgnoreCase))
        {
            reason = "WRONG_BOMBSITE_FOR_PLAN";
            return false;
        }

        BombState = new TrBombStateSnapshot(TrBombLifecycleState.PLANTING, slot, slot, null, x, y, z, tick);
        _phaseBySlot[slot] = TrExecutionPhase.PLANTING;
        PlantStartCount++;
        reason = "PLANT_STARTED";
        return true;
    }

    public bool InterruptPlant(int slot, int tick, string interruptReason)
    {
        if (BombState == null || BombState.State != TrBombLifecycleState.PLANTING || BombState.PlantingSlot != slot)
            return false;
        bool stillAlive = !_deadSlots.Contains(slot);
        BombState = new TrBombStateSnapshot(
            stillAlive ? TrBombLifecycleState.CARRIED : TrBombLifecycleState.DROPPED,
            stillAlive ? slot : null,
            null,
            null,
            BombState.X, BombState.Y, BombState.Z,
            tick);
        if (stillAlive) _phaseBySlot[slot] = TrExecutionPhase.SITE_CONTROL;
        PlantInterruptCount++;
        return true;
    }

    public bool CompletePlant(int slot, int tick, out string reason)
    {
        if (ActivePlan == null || BombState == null)
        {
            reason = "NO_ACTIVE_PLAN";
            return false;
        }
        if (BombState.State == TrBombLifecycleState.PLANTED_A || BombState.State == TrBombLifecycleState.PLANTED_B)
        {
            reason = "ALREADY_PLANTED_IDEMPOTENT";
            return false;
        }
        if (BombState.State != TrBombLifecycleState.PLANTING || BombState.PlantingSlot != slot || _deadSlots.Contains(slot))
        {
            reason = "INVALID_PLANT_COMPLETION_STATE";
            return false;
        }

        var plantedState = string.Equals(ActivePlan.TargetBombsite, "A", StringComparison.OrdinalIgnoreCase)
            ? TrBombLifecycleState.PLANTED_A
            : TrBombLifecycleState.PLANTED_B;
        BombState = new TrBombStateSnapshot(plantedState, null, null, ActivePlan.TargetBombsite, BombState.X, BombState.Y, BombState.Z, tick);
        PlantCompletionCount++;

        foreach (int s in _leasedSlots)
        {
            if (!_deadSlots.Contains(s)) _phaseBySlot[s] = TrExecutionPhase.POST_PLANT_HOLD;
        }
        reason = "PLANT_COMPLETED_POST_PLANT_ACTIVE";
        return true;
    }

    public bool TryPickupDroppedBomb(int slot, int tick, out string reason)
    {
        if (BombState == null || BombState.State != TrBombLifecycleState.DROPPED)
        {
            reason = "BOMB_NOT_DROPPED";
            return false;
        }
        if (!_leasedSlots.Contains(slot) || _deadSlots.Contains(slot))
        {
            reason = "PICKUP_SLOT_INVALID";
            return false;
        }
        BombState = new TrBombStateSnapshot(TrBombLifecycleState.CARRIED, slot, null, null, BombState.X, BombState.Y, BombState.Z, tick);
        _roleBySlot[slot] = TrFullTeamRole.TR_BOMB_CARRIER;
        reason = "BOMB_PICKED_UP_NEW_CARRIER";
        return true;
    }

    public TrMemberLossResult HandleMemberLoss(int deadSlot, float x, float y, float z, int tick)
    {
        if (!_leasedSlots.Contains(deadSlot))
        {
            return new TrMemberLossResult(deadSlot, TrFullTeamRole.TR_SUPPORT, false, false, null, null, false, "SLOT_NOT_LEASED");
        }

        var lostRole = _roleBySlot.TryGetValue(deadSlot, out var r) ? r : TrFullTeamRole.TR_SUPPORT;
        _deadSlots.Add(deadSlot);
        _leasedSlots.Remove(deadSlot);
        _phaseBySlot[deadSlot] = TrExecutionPhase.ABORTED;
        MemberLossCount++;

        bool bombDropped = false;
        int? newCarrier = null;
        int? promotedEntry = null;

        // If bomb carrier died before plant completion -> drop bomb and deterministically assign nearest/next alive TR
        if (BombState != null && (BombState.CarrierSlot == deadSlot || BombState.PlantingSlot == deadSlot) &&
            BombState.State != TrBombLifecycleState.PLANTED_A && BombState.State != TrBombLifecycleState.PLANTED_B)
        {
            bombDropped = true;
            BombState = new TrBombStateSnapshot(TrBombLifecycleState.DROPPED, null, null, null, x, y, z, tick);
            var survivorSlots = _leasedSlots.Where(s => !_deadSlots.Contains(s)).OrderBy(s => s).ToList();
            if (survivorSlots.Count > 0)
            {
                // Prefer TR_SUPPORT or closest alive TR to take carrier duty
                newCarrier = survivorSlots.FirstOrDefault(s => _roleBySlot.TryGetValue(s, out var sr) && sr == TrFullTeamRole.TR_SUPPORT);
                if (newCarrier == 0) newCarrier = survivorSlots[0];
                _roleBySlot[newCarrier.Value] = TrFullTeamRole.TR_BOMB_CARRIER;
            }
        }

        // If TR_ENTRY_1 died -> promote TR_ENTRY_2 to lead entry
        if (lostRole == TrFullTeamRole.TR_ENTRY_1)
        {
            var entry2 = _leasedSlots.FirstOrDefault(s => !_deadSlots.Contains(s) && _roleBySlot.TryGetValue(s, out var sr) && sr == TrFullTeamRole.TR_ENTRY_2);
            if (entry2 > 0)
            {
                _roleBySlot[entry2] = TrFullTeamRole.TR_ENTRY_1;
                promotedEntry = entry2;
            }
        }

        bool planCancelled = _leasedSlots.Count == 0;
        if (planCancelled) ActivePlan = null;

        return new TrMemberLossResult(
            DeadSlot: deadSlot,
            LostRole: lostRole,
            AuthorityRevoked: true,
            BombDropped: bombDropped,
            NewCarrierSlot: newCarrier,
            PromotedEntrySlot: promotedEntry,
            PlanCancelled: planCancelled,
            Reason: planCancelled ? "ALL_TR_DEAD_PLAN_CANCELLED" : "MEMBER_LOSS_REASSIGNED");
    }

    public TrTickDecision EvaluateBotTick(int slot, int tick, float x, float y, float z, bool contactActive)
    {
        if (!IsSlotControlledByTrV4(slot) || ActivePlan == null)
        {
            return new TrTickDecision(slot, false, TrFullTeamRole.TR_SUPPORT, TrExecutionPhase.IDLE, x, y, z, 0f, false, false, "NOT_CONTROLLED");
        }

        _lastPosBySlot[slot] = (x, y, z);
        var m = ActivePlan.Members.First(mp => mp.Slot == slot);
        var role = _roleBySlot.TryGetValue(slot, out var r) ? r : m.Role;
        var phase = _phaseBySlot.TryGetValue(slot, out var p) ? p : TrExecutionPhase.SPAWN_EGRESS;

        if (phase == TrExecutionPhase.SPAWN_EGRESS && (tick - CommitStartTick) >= m.DepartureDelayTicks)
        {
            phase = TrExecutionPhase.STAGING;
            _phaseBySlot[slot] = phase;
        }

        TrWaypoint target = phase switch
        {
            TrExecutionPhase.SPAWN_EGRESS or TrExecutionPhase.STAGING => m.StagingPoint,
            TrExecutionPhase.ENTRY_PUSH or TrExecutionPhase.SITE_CONTROL => m.EntryOrControlPoint,
            TrExecutionPhase.PLANTING => ActivePlan.PlantTargetPoint,
            TrExecutionPhase.POST_PLANT_HOLD => m.PostPlantPoint,
            TrExecutionPhase.REGROUP_OR_CANCEL => m.FallbackPoint,
            _ => m.EntryOrControlPoint,
        };

        double dist = Math.Sqrt((target.X - x) * (target.X - x) + (target.Y - y) * (target.Y - y));
        if (phase == TrExecutionPhase.STAGING && dist <= 72.0)
        {
            phase = TrExecutionPhase.ENTRY_PUSH;
            _phaseBySlot[slot] = phase;
            target = m.EntryOrControlPoint;
        }
        else if (phase == TrExecutionPhase.ENTRY_PUSH && dist <= 72.0)
        {
            phase = TrExecutionPhase.SITE_CONTROL;
            _phaseBySlot[slot] = phase;
        }

        bool reqPlant = phase == TrExecutionPhase.SITE_CONTROL
            && BombState?.State == TrBombLifecycleState.CARRIED
            && BombState.CarrierSlot == slot
            && !contactActive
            && Math.Sqrt(Math.Pow(ActivePlan.PlantTargetPoint.X - x, 2) + Math.Pow(ActivePlan.PlantTargetPoint.Y - y, 2)) <= 84.0;

        bool holdStop = (phase == TrExecutionPhase.SPAWN_EGRESS && (tick - CommitStartTick) < m.DepartureDelayTicks)
            || (phase == TrExecutionPhase.POST_PLANT_HOLD && dist <= 56.0)
            || phase == TrExecutionPhase.PLANTING;

        return new TrTickDecision(
            slot,
            true,
            role,
            phase,
            target.X, target.Y, target.Z, target.YawDeg,
            holdStop,
            reqPlant,
            contactActive ? "CONTACT_ENGAGED_ADAPTIVE" : $"PHASE_{phase}");
    }

    public void CancelAndRegroup(int tick, string reason)
    {
        if (!IsActive) return;
        foreach (int s in _leasedSlots)
        {
            if (!_deadSlots.Contains(s)) _phaseBySlot[s] = TrExecutionPhase.REGROUP_OR_CANCEL;
        }
    }

    public void OnRoundEndOrUnload(int tick, string reason = "ROUND_END_CLEANUP")
    {
        _leasedSlots.Clear();
        _deadSlots.Clear();
        _phaseBySlot.Clear();
        _roleBySlot.Clear();
        _lastPosBySlot.Clear();
        ActivePlan = null;
        BombState = null;
        CommitStartTick = -1;
    }
}
