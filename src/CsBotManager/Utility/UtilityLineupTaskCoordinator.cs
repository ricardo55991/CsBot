using System.Collections.Concurrent;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Tactics;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

internal sealed class Cs2UtilityTaskRuntimeAdapter : IUtilityTaskRuntimeAdapter
{
    private readonly BotLocomotionDriver _driver;

    public Cs2UtilityTaskRuntimeAdapter(BotLocomotionDriver driver)
    {
        _driver = driver;
    }

    public float CurrentServerTime
    {
        get { try { return Server.CurrentTime; } catch { return 0f; } }
    }
    public int CurrentServerTick
    {
        get { try { return Server.TickCount; } catch { return 0; } }
    }
    public long CurrentRoundId => _driver.GetCurrentRoundId?.Invoke() ?? 1;

    public bool IsTeamControlled(CsTeam team)
    {
        return _driver.IsTeamControlledByCsBot == null || _driver.IsTeamControlledByCsBot(team);
    }

    public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
    {
        botName = string.Empty;
        team = CsTeam.None;
        isEnemyVisible = false;
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return false;
        botName = bot.PlayerName ?? $"slot_{slot}";
        team = bot.Team;
        isEnemyVisible = pawn.Bot?.IsEnemyVisible ?? false;
        if (!isEnemyVisible && _driver.PerceptionService != null)
        {
            float now = 0f;
            try { now = Server.CurrentTime; } catch { }
            isEnemyVisible = _driver.PerceptionService.HasConfirmedVisualEnemyThreatPure(bot, Utilities.GetPlayers(), now);
        }
        return true;
    }

    public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
    {
        snapshot = default;
        var bot = Utilities.GetPlayerFromSlot(slot);
        var pawn = bot?.PlayerPawn.Value;
        if (bot == null || !bot.IsValid || pawn == null || !pawn.IsValid || pawn.AbsOrigin == null) return false;

        var origin = pawn.AbsOrigin;
        var vel = pawn.AbsVelocity;
        var eye = pawn.EyeAngles;
        var ms = pawn.MovementServices as CCSPlayer_MovementServices;

        float duckAmount = 0.0f;
        float duckSpeed = 0.0f;
        byte ducked = 0;
        byte ducking = 0;
        byte desiresDuck = 0;

        if (ms != null)
        {
            try
            {
                duckAmount = ms.DuckAmount;
                duckSpeed = ms.DuckSpeed;
                ducked = ms.Ducked ? (byte)1 : (byte)0;
                ducking = ms.Ducking ? (byte)1 : (byte)0;
                desiresDuck = ms.DesiresDuck ? (byte)1 : (byte)0;
            }
            catch { }
        }

        snapshot = new PawnPhysicalSnapshot(
            OriginX: origin.X,
            OriginY: origin.Y,
            OriginZ: origin.Z,
            VelX: vel?.X ?? 0.0f,
            VelY: vel?.Y ?? 0.0f,
            VelZ: vel?.Z ?? 0.0f,
            Pitch: eye?.X ?? 0.0f,
            Yaw: eye?.Y ?? 0.0f,
            EntityFlags: pawn.Flags,
            MoveType: (byte)pawn.MoveType,
            ActualMoveType: (byte)pawn.ActualMoveType,
            DuckAmount: duckAmount,
            DuckSpeed: duckSpeed,
            Ducked: ducked,
            Ducking: ducking,
            DesiresDuck: desiresDuck,
            LadderNormalX: 0f,
            LadderNormalY: 0f,
            LadderNormalZ: 0f);
        return true;
    }

    public bool HasUtilityDefInInventory(int slot, int weaponDefIndex)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        return BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, weaponDefIndex);
    }

    public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) =>
        IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav: false);

    public bool IsSlotLockedForUtilityLineup(int slot, out string lockReason, bool allowRetakeApproachCriticalNav = false)
    {
        if (IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav))
            return true;
        if (_driver.IsSlotInActiveV4Plan?.Invoke(slot) == true)
        {
            lockReason = "ObjectiveLock:PositioningV4PlanMember";
            return true;
        }
        return false;
    }

    public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav)
    {
        lockReason = string.Empty;
        if (_driver.IsV4ControlledSlot?.Invoke(slot) == true)
        {
            lockReason = "ObjectiveLock:PositioningV4Lease";
            return true;
        }
        if (_driver.IsCtV4ControlledSlot?.Invoke(slot) == true)
        {
            lockReason = "ObjectiveLock:PositioningV4CtLease";
            return true;
        }
        if (_driver.IsOpeningCanaryActiveSlot?.Invoke(slot) == true)
        {
            lockReason = "ObjectiveLock:OpeningCanaryLeaseBlocked";
            return true;
        }

        var bot = Utilities.GetPlayerFromSlot(slot);
        var pawn = bot?.PlayerPawn.Value;
        if (pawn != null && pawn.IsValid)
        {
            try
            {
                if (pawn.IsDefusing)
                {
                    lockReason = "BombObjective:Defusing";
                    return true;
                }
                if (_driver.GetNavState(slot)?.IsDefuseLocked == true)
                {
                    lockReason = "BombObjective:DefuseLocked";
                    return true;
                }
                if (_driver.IsTacticalSaveActive && bot?.Team == CsTeam.CounterTerrorist)
                {
                    lockReason = "BombObjective:TacticalSave";
                    return true;
                }
                var activeWep = pawn.WeaponServices?.ActiveWeapon.Value;
                if (activeWep != null && activeWep.IsValid &&
                    string.Equals(activeWep.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
                {
                    var c4 = activeWep.As<CC4>();
                    if (c4 != null && c4.IsValid && c4.StartedArming)
                    {
                        lockReason = "BombObjective:Planting";
                        return true;
                    }
                }
                if (BotLocomotionDriver.HasC4(bot))
                {
                    lockReason = "BombObjective:C4Carrier";
                    return true;
                }
            }
            catch { }
        }

        var nav = _driver.GetNavState(slot);
        if (nav != null && nav.Priority >= BotOrderPriority.Critical_SaveOrPivot)
        {
            bool exemptRetakeApproach = allowRetakeApproachCriticalNav
                && nav.Priority == BotOrderPriority.Critical_SaveOrPivot
                && bot?.Team == CsTeam.CounterTerrorist
                && !_driver.IsTacticalSaveActive;
            if (!exemptRetakeApproach)
            {
                lockReason = $"BombObjective:NavPriority({nav.Priority})";
                return true;
            }
        }

        return false;
    }

    public bool CanAuthorizeWeaponWriter(int slot, string writerId)
    {
        return _driver.CanExternalWriterModifyWeapon(slot, writerId, false);
    }

    public bool TryAuthorizeWeaponWriter(int slot, string writerId)
    {
        return _driver.TryAuthorizeWeaponWrite(slot, writerId, false);
    }

    public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot)
    {
        var cur = _driver.GetNavState(slot);
        if (cur == null)
        {
            return new UtilityTaskPreNavSnapshot(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        }
        return new UtilityTaskPreNavSnapshot(
            true,
            cur.TargetSpot,
            cur.TargetX,
            cur.TargetY,
            cur.TargetZ,
            cur.LookX,
            cur.LookY,
            cur.LookZ,
            cur.Stance,
            cur.Hurry,
            cur.Priority);
    }

    public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) =>
        PublishStandSpotNavigation(slot, targetX, targetY, targetZ, lookX, lookY, lookZ, hurry, forceRepath: false);

    public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry, bool forceRepath)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;
        var nav = _driver.GetNavState(slot);
        if (!forceRepath &&
            nav != null &&
            MathF.Abs(nav.TargetX - targetX) <= 18f &&
            MathF.Abs(nav.TargetY - targetY) <= 18f &&
            MathF.Abs(nav.TargetZ - targetZ) <= 24f &&
            !nav.IsHoldingSpot &&
            nav.HoldDurationRemaining <= 0f)
        {
            return;
        }
        _driver.NavigateToUtilityStandSpot(
            bot,
            targetX,
            targetY,
            targetZ,
            lookX,
            lookY,
            lookZ,
            hurry: hurry);
    }

    public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ)
    {
        _driver.Arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = slot,
            BotName = botName,
            GameTick = gameTick,
            CurrentTime = now,
            Source = MovementIntentSource.TacticalNavigation,
            Kind = MovementCommandKind.HoldStop,
            Reason = "UtilityTaskStabilizeBrake",
            ExpiresAtTime = now + 0.10f,
            UseUsercmdVelocity = false,
            GoalX = targetX,
            GoalY = targetY,
            GoalZ = targetZ,
            IsStopping = true,
            WaitDurationSeconds = 0.25f,
            IsHoldAuthorized = true,
            ExpectedMovement = false,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            LookDuration = 0.5f,
            LookTolerance = 3.0f
        });
    }

    public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api)
    {
        _driver.Arbitrator.CancelActiveUsercmdMovement(slot, api);
    }

    public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex)
    {
        activeDefIndex = null;
        var bot = Utilities.GetPlayerFromSlot(slot);
        var active = bot?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (active == null || !active.IsValid) return false;
        try
        {
            activeDefIndex = active.AttributeManager.Item.ItemDefinitionIndex;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryReadWeaponEquipSnapshot(int slot, out UtilityWeaponEquipSnapshot snapshot, bool isCombatEmergency = false)
    {
        snapshot = default;
        var bot = Utilities.GetPlayerFromSlot(slot);
        var pawn = bot?.PlayerPawn.Value;
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive || pawn == null || !pawn.IsValid)
            return false;

        string activeName = string.Empty;
        int? activeDef = null;
        int nextPrimaryAttackTick = 0;
        bool deployReady = false;
        int tick = 0;
        try { tick = Server.TickCount; } catch { }

        try
        {
            var active = pawn.WeaponServices?.ActiveWeapon?.Value;
            if (active != null && active.IsValid)
            {
                activeName = active.DesignerName ?? string.Empty;
                try { activeDef = active.AttributeManager.Item.ItemDefinitionIndex; } catch { }
                try { nextPrimaryAttackTick = active.NextPrimaryAttackTick; } catch { }
                deployReady = nextPrimaryAttackTick <= tick;
            }
        }
        catch { }

        bool isFirearm = CsBotManager.Combat.ProDuelAndPreAimController.IsFirearmWeapon(activeName)
            && !activeName.Contains("taser", StringComparison.OrdinalIgnoreCase)
            && !activeName.Contains("healthshot", StringComparison.OrdinalIgnoreCase)
            && !activeName.Contains("shield", StringComparison.OrdinalIgnoreCase);
        bool canWrite = _driver.WeaponAuthorityGate.CanExternalWriterModify(
            slot, "UTILITY_TASK_COORDINATOR", isCombatEmergency);
        string authReason = canWrite ? "OK" : "BLOCKED_BY_AUTHORITY_GATE";
        snapshot = new UtilityWeaponEquipSnapshot(
            ActiveWeaponName: activeName,
            ActiveWeaponDef: activeDef,
            IsFirearm: isFirearm,
            DeployReady: deployReady && isFirearm,
            NextPrimaryAttackTick: nextPrimaryAttackTick,
            AuthorityCanWrite: canWrite,
            AuthorityReason: authReason);
        return true;
    }

    public void RestoreBestFirearm(int slot)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot != null && bot.IsValid && bot.PawnIsAlive)
        {
            if (!_driver.WeaponAuthorityGate.TryAuthorizeWrite(slot, "UTILITY_TASK_RESTORE_FIREARM", true, Server.TickCount, "utility_task_restore_firearm"))
                return;
            _driver.ForceEquipBestFirearm(bot, "UTILITY_LINEUP_TASK_COORDINATOR", authorizationChecked: true);
        }
    }

    public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;

        if (overrideX.HasValue && overrideY.HasValue && overrideZ.HasValue)
        {
            _driver.NavigateToPosition(
                bot,
                overrideX.Value,
                overrideY.Value,
                overrideZ.Value,
                null,
                null,
                null,
                hurry: false,
                stance: EngagementStance.AGGRESSIVE_POKE,
                priority: BotOrderPriority.Medium_Tactical);
            return;
        }

        // Anti-empilhamento CT pós-smoke: se o destino restaurado é o próprio StandSpot sem TargetSpot
        // ou está a <= 120u de outro CT vivo no mesmo site, move para um spot CT alternativo desocupado (>= 180u).
        if (bot.Team == CsTeam.CounterTerrorist && !_driver.IsBombPlanted && _driver.MapProfileManager != null)
        {
            var botOrigin = bot.PlayerPawn.Value?.AbsOrigin;
            if (botOrigin != null)
            {
                float destX = preNav.HadSavedState ? preNav.TargetX : botOrigin.X;
                float destY = preNav.HadSavedState ? preNav.TargetY : botOrigin.Y;
                float distToOrigin2D = MathF.Sqrt((destX - botOrigin.X) * (destX - botOrigin.X) + (destY - botOrigin.Y) * (destY - botOrigin.Y));

                float nearestAllyDist2D = float.MaxValue;
                var aliveAllies = new List<(float X, float Y)>();
                foreach (var ally in Utilities.GetPlayers())
                {
                    if (ally == null || !ally.IsValid || !ally.PawnIsAlive || ally.Slot == slot || ally.Team != CsTeam.CounterTerrorist) continue;
                    var ap = ally.PlayerPawn.Value?.AbsOrigin;
                    if (ap == null) continue;
                    aliveAllies.Add((ap.X, ap.Y));
                    float d = MathF.Sqrt((ap.X - destX) * (ap.X - destX) + (ap.Y - destY) * (ap.Y - destY));
                    if (d < nearestAllyDist2D) nearestAllyDist2D = d;
                }

                bool hasSavedTargetSpot = preNav.HadSavedState && preNav.TargetSpot != null;
                if (UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
                        isCt: true,
                        isBombPlanted: false,
                        hasSavedTargetSpot: hasSavedTargetSpot,
                        distToThrowOrigin2D: distToOrigin2D,
                        nearestHoldingAllyDist2D: nearestAllyDist2D))
                {
                    var tacCtx = _driver.UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(slot) ?? ("", false, false);
                    var desiredSite = MapSiteResolver.ResolveSiteCodeOnly(tacCtx.AssignedSite);
                    if (desiredSite is ResolvedSite.A or ResolvedSite.B or ResolvedSite.Mid)
                    {
                        var altSpot = _driver.MapProfileManager.CurrentProfile.Spots
                            .Where(s =>
                                (string.Equals(s.Side, "CT", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(s.Side, "CounterTerrorist", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(s.Side, "ANY", StringComparison.OrdinalIgnoreCase)) &&
                                MapSiteResolver.Resolve(s.Sector, _driver.MapProfileManager).Site == desiredSite &&
                                !string.Equals(s.Id, preNav.TargetSpot?.Id, StringComparison.OrdinalIgnoreCase) &&
                                MathF.Sqrt((s.X - botOrigin.X) * (s.X - botOrigin.X) + (s.Y - botOrigin.Y) * (s.Y - botOrigin.Y)) >= 160.0f &&
                                aliveAllies.All(a => MathF.Sqrt((a.X - s.X) * (a.X - s.X) + (a.Y - s.Y) * (a.Y - s.Y)) >= 180.0f))
                            .OrderBy(s => MathF.Sqrt((s.X - botOrigin.X) * (s.X - botOrigin.X) + (s.Y - botOrigin.Y) * (s.Y - botOrigin.Y)))
                            .FirstOrDefault();
                        if (altSpot != null)
                        {
                            _driver.NavigateToSpot(
                                bot,
                                altSpot,
                                false,
                                EngagementStance.PASSIVE_HOLD,
                                BotOrderPriority.Medium_Tactical);
                            return;
                        }
                    }
                }
            }
        }

        if (preNav.HadSavedState)
        {
            if (preNav.TargetSpot != null)
            {
                _driver.NavigateToSpot(bot, preNav.TargetSpot, preNav.Hurry, preNav.Stance, preNav.Priority);
            }
            else
            {
                _driver.NavigateToPosition(
                    bot,
                    preNav.TargetX,
                    preNav.TargetY,
                    preNav.TargetZ,
                    preNav.LookX,
                    preNav.LookY,
                    preNav.LookZ,
                    preNav.Hurry,
                    preNav.Stance,
                    preNav.Priority);
            }
        }
    }

    public void PublishAntiFlashTurnAway(int slot, string botName, int gameTick, float now, float throwYawDeg, float originX, float originY, float originZ)
    {
        float awayYawRad = (throwYawDeg + 180.0f) * (MathF.PI / 180.0f);
        float lookX = originX + MathF.Cos(awayYawRad) * 400.0f;
        float lookY = originY + MathF.Sin(awayYawRad) * 400.0f;
        float lookZ = originZ + 12.0f;
        _driver.Arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = slot,
            BotName = botName,
            GameTick = gameTick,
            CurrentTime = now,
            Source = MovementIntentSource.TacticalNavigation,
            Kind = MovementCommandKind.HoldStop,
            Reason = "AntiFlashTurnAway",
            ExpiresAtTime = now + 1.80f,
            UseUsercmdVelocity = false,
            GoalX = originX,
            GoalY = originY,
            GoalZ = originZ,
            IsStopping = true,
            WaitDurationSeconds = 0.25f,
            IsHoldAuthorized = true,
            ExpectedMovement = false,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            LookDuration = 1.75f,
            LookTolerance = 10.0f
        });
    }

    public void SetAntiFlashLookOverride(int slot, float lookX, float lookY, float lookZ, float expiresAt, int throwerSlot, string taskId)
    {
        _driver.Arbitrator.SetAntiFlashLookOverride(slot, lookX, lookY, lookZ, expiresAt, throwerSlot, taskId);
    }

    public void ClearAntiFlashLookByTask(string taskId)
    {
        _driver.Arbitrator.ClearAntiFlashLookByTask(taskId);
    }
    public bool TryGetAntiFlashDiag(int slot, out MovementArbitrator.AntiFlashDiagSnapshot diag) =>
        _driver.Arbitrator.TryGetAntiFlashDiag(slot, out diag);
    public (string ControllerName, bool HasMovementOrder, bool IsLegitimateHold) GetPostThrowControllerState(int slot)
    {
        var nav = _driver.GetNavState(slot);
        bool v4Tr = _driver.IsV4ControlledSlot?.Invoke(slot) == true;
        bool v4Ct = _driver.IsCtV4ControlledSlot?.Invoke(slot) == true;
        string ctrl = v4Tr ? "PositioningV4_TR"
            : v4Ct ? "PositioningV4_CT"
            : nav != null ? "BotLocomotionDriver_NavMesh"
            : "NativeOrArbitrator";

        if (v4Tr || v4Ct)
        {
            return (ctrl, true, false);
        }
        if (nav == null)
        {
            return (ctrl, false, true);
        }
        bool legHold = nav.IsHoldingSpot || nav.HoldDurationRemaining > 0.1f;
        bool hasMoveOrder = !legHold && (MathF.Abs(nav.TargetX) > 1f || MathF.Abs(nav.TargetY) > 1f);
        return (ctrl, hasMoveOrder, legHold);
    }

    public PostThrowDiagnosticState GetPostThrowDiagnosticState(int slot, float now)
    {
        var (ctrl, hasMove, isHold) = GetPostThrowControllerState(slot);
        bool objLocked = IsSlotObjectiveOrLeaseLocked(slot, out _);
        bool enemyVis = false;
        float speed2D = 0f;
        float? remDist = null;
        if (TryReadPhysicalSnapshot(slot, out var snap))
        {
            speed2D = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
            var nav = _driver.GetNavState(slot);
            if (nav != null && (MathF.Abs(nav.TargetX) > 1f || MathF.Abs(nav.TargetY) > 1f))
            {
                float dx = nav.TargetX - snap.OriginX;
                float dy = nav.TargetY - snap.OriginY;
                remDist = MathF.Sqrt(dx * dx + dy * dy);
            }
        }
        IsSlotAlive(slot, out _, out _, out enemyVis);

        string? winSrc = null;
        string? winReason = null;
        float? intentAge = null;
        int? orderVer = null;
        if (_driver.Arbitrator.TryGetLastAppliedDecision(slot, out var applied))
        {
            winSrc = applied.WinningSource.ToString();
            winReason = applied.Reason;
            intentAge = MathF.Max(0f, now - applied.AppliedTime);
            orderVer = applied.OrderVersion;
            if (applied.IsHoldAuthorized || (applied.IsStopping && !applied.ExpectedMovement))
            {
                isHold = true;
            }
            if (applied.WinningSource is MovementIntentSource.CounterStrafe)
            {
                enemyVis = true;
            }
            if (applied.WinningSource is MovementIntentSource.BombObjective)
            {
                objLocked = true;
            }
        }

        return new PostThrowDiagnosticState(
            ctrl, hasMove, isHold, enemyVis, objLocked,
            winSrc, winReason, intentAge, orderVer, remDist, speed2D);
    }
}

public sealed record UtilityOpportunitySample(
    float ServerTime,
    long RoundId,
    string Side,
    string UtilityKind,
    string LineupId,
    string TargetSectorId,
    string ActiveStrategy,
    int? BotSlot,
    string BotRole,
    bool HasInventory,
    float? EstimatedEtaSeconds,
    bool FlashSafetyApproved,
    string Decision,
    string Category,
    string Detail);

public sealed record DeathReassignmentCandidateDiag(
    int Slot,
    string BotName,
    bool HasInventory,
    bool IsC4Carrier,
    bool IsEnemyVisible,
    bool IsObjectiveLocked,
    bool IsActiveUtility,
    float? EstimatedEtaSeconds,
    bool Viable,
    string ReasonCode,
    string Detail);

public sealed record DeathReassignmentAuditRecord(
    float ServerTime,
    long RoundId,
    int DeadSlot,
    string DeadBotName,
    string Side,
    string UtilityKind,
    string TargetSectorId,
    string OriginalReservationId,
    int? SelectedSubstituteSlot,
    string SelectedLineupId,
    bool HandoffEnqueued,
    string OutcomeReason,
    IReadOnlyList<DeathReassignmentCandidateDiag> CandidatesEvaluated);

/// <summary>
/// Coordenador tático de produção para tarefas completas de utilitária:
/// Planned -> NavigatingToStandSpot -> DeceleratingAndStabilizing -> ExecutingReplay -> RestoringAndContinuing.
/// Funciona sem teleporte nem calibração em partida real, respeitando MovementArbitrator, MLMOVE e PositioningV4.
/// </summary>
public sealed partial class UtilityLineupTaskCoordinator
{
    public const float DefaultNavigationTimeoutSeconds = 14.0f;
    public const float LineupStabilizationTimeoutSeconds = 2.5f;
    public const float AdHocStabilizationTimeoutSeconds = 1.5f;
    public const float PostThrowContinuityWaitTimeoutSeconds = 2.0f;
    public const float SchedulerIntervalSeconds = 0.50f;
    public const float LineupCooldownPerRoundSeconds = 26.0f;

    private sealed class ActiveUtilityTask
    {
        public string TaskId { get; init; } = string.Empty;
        public string ReservationId { get; init; } = string.Empty;
        public long RoundId { get; init; }
        public int Slot { get; init; }
        public string BotName { get; init; } = string.Empty;
        public CsTeam Team { get; init; }
        public int WeaponDefIndex { get; init; }
        public string UtilityKind { get; init; } = string.Empty;
        public UtilityLineupEntry? Lineup { get; init; }
        public UtilityLineupEntry? SyntheticEvalEntry { get; init; }
        public string TargetSectorId { get; init; } = string.Empty;
        public string TargetSite { get; init; } = string.Empty;
        public string CallerSource { get; init; } = string.Empty;
        public bool IsLineupTask { get; init; }
        public bool IsInternalContextAllowed { get; init; }
        public float StandX { get; init; }
        public float StandY { get; init; }
        public float StandZ { get; init; }
        public float ArrivalRadius2D { get; init; }
        public float OriginToleranceUnits { get; init; }
        public float ThrowPitch { get; set; }
        public float ThrowYaw { get; set; }
        public string ThrowType { get; init; } = "STAND";
        public float LookX { get; set; }
        public float LookY { get; set; }
        public float LookZ { get; set; }
        public float? WarningSentAt { get; set; }
        public float NavigationTimeoutSeconds { get; init; }
        public float StabilizationTimeoutSeconds { get; init; }
        public float? ContinuationX { get; init; }
        public float? ContinuationY { get; init; }
        public float? ContinuationZ { get; init; }
        public UtilityTaskPreNavSnapshot PreNav { get; set; } = default!;
        public UtilityTaskStage Stage { get; set; } = UtilityTaskStage.Planned;
        public float StageStartedAt { get; set; }
        public float CreatedAt { get; init; }
        public float StartX { get; init; }
        public float StartY { get; init; }
        public float? LastFailDist2D { get; set; }
        public PawnPhysicalSnapshot? LastInvalidPhysSnap { get; set; }
        public int? LastBotApiWeaponDef { get; set; }
        public float LastDiagLogAt { get; set; } = -999f;
        public string LastBlockReason { get; set; } = string.Empty;
        public int ReApproachCount { get; set; }
        public float BestDist2D { get; set; } = float.MaxValue;
        public float LastProgressAt { get; set; }
        public int StallRepathCount { get; set; }
        public FlashSafetyEvaluation? PreThrowFlashEval { get; set; }
        public FlashSafetyAuditRecord? FlashAuditRecord { get; set; }
        public UtilityTaskTraceRecord Trace { get; init; } = null!;
    }

    private sealed class PendingDetonationObservation
    {
        public UtilityTaskTraceRecord Trace { get; init; } = null!;
        public long RoundId { get; init; }
        public string? ReservationId { get; init; }
        public string? ThrowId { get; init; }
        public int Slot { get; init; }
        public CsTeam Team { get; init; }
        public string UtilityKind { get; init; } = string.Empty;
        public UtilityLineupEntry? EvalEntry { get; init; }
        public float? IntendedTargetX { get; init; }
        public float? IntendedTargetY { get; init; }
        public float? IntendedTargetZ { get; init; }
        public float IntendedTargetRadius { get; init; } = 280f;
        public float StandX { get; init; }
        public float StandY { get; init; }
        public float StandZ { get; init; }
        public float ThrownAt { get; init; }
        public FlashSafetyAuditRecord? FlashAuditRecord { get; init; }
    public FlashContextualTacticalRecord? FlashTacticalRecord { get; init; }
        public int? MatchedEntityId { get; set; }
        public float DetonatedAt { get; set; } = -1f;
        public LineupTargetReference? DetTargetRef { get; set; }
        public float DetX { get; set; }
        public float DetY { get; set; }
        public float DetZ { get; set; }
        public float DetErr2D { get; set; }
        public float DetDz { get; set; }
        public float DetDistThrower2D { get; set; }
    }

    private readonly DeterministicUtilityThrowCoordinator _throwCoordinator;
    private readonly UtilityLifecycleTracker _lifecycleTracker;
    private readonly UtilityLineupCatalog _catalog;
    private MapProfileManager? _mapProfileManager;
    private readonly IUtilityTaskRuntimeAdapter _runtime;

    private readonly ConcurrentDictionary<int, ActiveUtilityTask> _activeBySlot = new();
    private readonly ConcurrentDictionary<(CsTeam Team, string LineupId), float> _lineupCooldownUntil = new();
    private readonly ConcurrentDictionary<int, float> _slotObjectiveBackoffUntil = new();
    private readonly ConcurrentDictionary<(int Slot, string LineupId), float> _slotLineupBackoffUntil = new();
    private readonly ConcurrentDictionary<UtilityThrowRejectionReason, long> _rejectionsByReason = new();
    private readonly ConcurrentDictionary<string, long> _filteredInviableByReason = new(StringComparer.Ordinal);
    private sealed class PendingContinuityObservation
    {
        public UtilityTaskTraceRecord Trace { get; init; } = null!;
        public int Slot { get; init; }
        public UtilityTaskPreNavSnapshot PreNav { get; init; } = default!;
        public float? ContinuationX { get; init; }
        public float? ContinuationY { get; init; }
        public float? ContinuationZ { get; init; }
        public float PostRestoreX { get; init; }
        public float PostRestoreY { get; init; }
        public float StartedAt { get; init; }
        public float MaxMoved2D { get; set; }
        public float MaxSpeed2D { get; set; }
        public int SamplesWithFreshAppliedMoveOrder { get; set; }
        public int SamplesWithExplicitHold { get; set; }
        public int SamplesWithCombatOrObjectiveOverride { get; set; }
        public int SamplesWithoutFreshOrder { get; set; }
        public int SamplesOrderNotConsumed { get; set; }
        public bool RecoveryAttempted { get; set; }
    }

    private sealed class ActiveAntiFlashTurnAway
    {
        public int Slot { get; init; }
        public string BotName { get; init; } = string.Empty;
        public float ThrowYawDeg { get; init; }
        public float OriginX { get; init; }
        public float OriginY { get; init; }
        public float OriginZ { get; init; }
        public float StartedAt { get; init; }
        public float ExpiresAt { get; init; }
    }

    private sealed class PendingCancelWeaponObservation
    {
        public UtilityTaskTraceRecord Trace { get; init; } = null!;
        public PreThrowCancelWeaponAuditRecord Audit { get; init; } = null!;
        public int Slot { get; init; }
        public int StartTick { get; init; }
    }

    public const int MaxPendingCancelWeaponObservations = 32;
    public const int PreThrowCancelWeaponObserveMaxTicks = 96; // 1.50s @ 64 Hz (cobre animacao real de deploy AK/M4/Galil/AWP)

    private readonly List<UtilityTaskTraceRecord> _completedTraces = new();
    private readonly List<PendingDetonationObservation> _pendingDetonations = new();
    private readonly List<UnattributedDetonationRecord> _unattributedDetonations = new();
    private readonly HashSet<(string Kind, int EntityId)> _seenTaskDetonationEntities = new();
    private readonly List<PendingContinuityObservation> _pendingContinuity = new();
    private readonly List<PendingCancelWeaponObservation> _pendingCancelWeaponObs = new();
    private long _unattributedDetonationsCount;
    private long _throwSeq;
    private readonly ConcurrentDictionary<int, ActiveAntiFlashTurnAway> _activeAntiFlashTurnAways = new();
    private readonly ConcurrentDictionary<string, long> _continuityClassCounts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _opportunityCounts = new(StringComparer.Ordinal);
    private readonly List<UtilityOpportunitySample> _opportunitySamples = new();
    private readonly List<DeathReassignmentAuditRecord> _reassignmentRecords = new();
    private readonly List<ContextualHeEvaluation> _heContextualEvaluations = new();
    private readonly ConcurrentDictionary<string, long> _heContextualBlocksByReason = new(StringComparer.Ordinal);
    private long _heContextualEvaluationsTotal;
    private long _heContextualApprovedTotal;
    private long _heContextualBlockedTotal;
    private readonly List<FlashContextualTacticalRecord> _flashContextualRecords = new();
    private readonly object _gate = new();

    private long _seq;
    private float _lastScheduleTime = -999f;
    private IBotControllerApi? _lastApi;
    private long _candidatesEvaluated;
    private long _tasksPlanned;
    private long _tasksAccepted;
    private long _standSpotArrivals;
    private long _stabilizedReadyCount;
    private long _throwsStarted;
    private long _throwsConfirmed;
    private long _detonationsConfirmed;
    private long _tacticalEffectsVerified;
    private long _legitimateCancellations;
    private long _continuityResumedCount;
    private long _controlResumedCount;
    private long _physicalMovementObservedCount;
    private long _reassignmentsTriggered;
    private long _reassignmentsSucceeded;
    private long _antiFlashTurnAwayCount;
    public const float ObjectiveLockSlotBackoffSeconds = 10.0f;
    public const float ObjectiveLockSlotLineupBackoffSeconds = 15.0f;
    public const float OutsideOriginSlotLineupBackoffSeconds = 20.0f;
    public const float ContextualFlashMinRangeUnits = 180.0f;
    public const float ContextualFlashMaxRangeUnits = 820.0f;
    public const float ContextualFlashMaxDzUnits = 220.0f;
    public const float ContextualFlashRicochetFailSafeRadiusUnits = 1150.0f;
    public const float ContextualFlashHardRadialFailSafeUnits = 415.0f;
    public const float ContextualFlashForwardHemisphereDotThreshold = -0.35f;
    public const float PhysicalMovementConfirmedThresholdUnits = 50.0f;

    public static bool TryResolveTacticalUtilityTarget(
        string? sectorOrSite,
        string? utilityKind,
        out float tx,
        out float ty,
        out float tz,
        out string resolvedSectorId) =>
        CsBotManager.Domain.Maps.MapUtilityTargetRegistry.Active.TryResolveTarget(
            sectorOrSite, utilityKind, out tx, out ty, out tz, out resolvedSectorId);

    public static bool TryResolveMirageTacticalUtilityTarget(
        string? sectorOrSite,
        string? utilityKind,
        out float tx,
        out float ty,
        out float tz,
        out string resolvedSectorId)
    {
        tx = 0f; ty = 0f; tz = 0f;
        resolvedSectorId = string.Empty;
        string key = (sectorOrSite ?? string.Empty).Trim().ToLowerInvariant();
        string kind = (utilityKind ?? string.Empty).Trim().ToLowerInvariant();
        bool isFlash = kind.Contains("flash");

        switch (key)
        {
            case "a_site_popflash":
            case "a_popflash":
                tx = -480f; ty = -1950f; tz = -110f; resolvedSectorId = "a_site_popflash"; return true;
            case "b_site_popflash":
            case "b_popflash":
                tx = -1920f; ty = 320f; tz = -110f; resolvedSectorId = "b_site_popflash"; return true;
            case "caverna":
            case "ramp_a":
            case "rampa_a":
            case "a_ramp":
            case "a":
                if (isFlash) { tx = -480f; ty = -1950f; tz = -110f; resolvedSectorId = "a_site_popflash"; return true; }
                tx = -80f; ty = -1720f; tz = -168f; resolvedSectorId = "caverna"; return true;
            case "palacio":
            case "palace":
                tx = 120f; ty = -2100f; tz = -40f; resolvedSectorId = "palacio"; return true;
            case "tapete_b":
            case "apps_b":
            case "apartamentos_b":
            case "b_apartments":
            case "b":
                if (isFlash) { tx = -1920f; ty = 320f; tz = -110f; resolvedSectorId = "b_site_popflash"; return true; }
                tx = -1820f; ty = 620f; tz = -150f; resolvedSectorId = "tapete_b"; return true;
            case "conector":
            case "connector":
                tx = -820f; ty = -840f; tz = -160f; resolvedSectorId = "conector"; return true;
            case "catwalk":
            case "short":
                tx = -950f; ty = -1050f; tz = -140f; resolvedSectorId = "catwalk"; return true;
            case "underpass":
                tx = -720f; ty = -1020f; tz = -220f; resolvedSectorId = "underpass"; return true;
            case "janela_meio":
            case "window":
                tx = -1380f; ty = -540f; tz = -120f; resolvedSectorId = "janela_meio"; return true;
            case "escada_a":
            case "stairs_a":
                tx = -540.6f; ty = -1443.6f; tz = -73.9f; resolvedSectorId = "escada_a"; return true;
            case "ct_a":
            case "ticket_a":
                tx = -1020.9f; ty = -2489.1f; tz = -168.0f; resolvedSectorId = "ct_a"; return true;
            case "mercado":
            case "market":
                tx = -1776.2f; ty = -622.2f; tz = -168.0f; resolvedSectorId = "mercado"; return true;
            case "b_van":
            case "van_b":
                tx = -1982.0f; ty = 703.0f; tz = -48.0f; resolvedSectorId = "b_van"; return true;
            case "b_short_pillar":
            case "short_pillar_b":
                tx = -1464.0f; ty = 180.0f; tz = -167.0f; resolvedSectorId = "b_short_pillar"; return true;
            case "b_bench":
            case "forest_bench_b":
                tx = -2531.0f; ty = 274.0f; tz = -168.0f; resolvedSectorId = "b_bench"; return true;
            default:
                return false;
        }
    }

    public const float ContextualFireInitialSpeedUnitsPerSec = 675.0f;
    public const float ContextualFireGravityUnitsPerSec2 = 320.0f;
    public const float ContextualFireMinPitchDeg = -40.0f;
    public const float ContextualFireMaxPitchDeg = 28.0f;
    /// <summary>Viés vertical nativo aplicado pelo CS2 ao lançar granadas (effectivePitch = throwPitch + bias).</summary>
    public const float ContextualFireLaunchPitchBiasDeg = -9.0f;

    public static void ComputeContextualParabolicAngles(
        float originX,
        float originY,
        float originZ,
        float aimX,
        float aimY,
        float aimZ,
        out float throwYaw,
        out float throwPitch,
        out float lookX,
        out float lookY,
        out float lookZ)
    {
        float eyeZ = originZ + 64.0f;
        float dx = aimX - originX;
        float dy = aimY - originY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float parabolicArcZ = Math.Clamp(dist2D * 0.40f, 160f, 650f);
        lookX = aimX;
        lookY = aimY;
        lookZ = aimZ + parabolicArcZ;
        throwYaw = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
        throwPitch = -MathF.Atan2(lookZ - eyeZ, MathF.Max(1.0f, dist2D)) * (180.0f / MathF.PI);
    }

    /// <summary>
    /// UTL-01: Solver balístico determinístico de arco baixo para molotov/incgrenade contextuais
    /// alinhado ao modelo físico calibrado de projétil (v0=675 u/s, g=320 u/s^2, bias=-9.0°).
    /// Retorna false (fail-closed) quando o alvo está fora do alcance parabólico viável.
    /// </summary>
    public static bool TrySolveContextualFireBallisticAngles(
        float originX,
        float originY,
        float originZ,
        float aimX,
        float aimY,
        float aimZ,
        out float throwYaw,
        out float throwPitch,
        out float lookX,
        out float lookY,
        out float lookZ,
        out float flightTimeSec,
        float initialSpeed = ContextualFireInitialSpeedUnitsPerSec,
        float gravity = ContextualFireGravityUnitsPerSec2)
    {
        throwYaw = 0f;
        throwPitch = 0f;
        lookX = aimX;
        lookY = aimY;
        lookZ = aimZ;
        flightTimeSec = 0f;

        if (!float.IsFinite(originX) || !float.IsFinite(originY) || !float.IsFinite(originZ) ||
            !float.IsFinite(aimX) || !float.IsFinite(aimY) || !float.IsFinite(aimZ) ||
            initialSpeed <= 1f || gravity <= 1f)
            return false;

        float eyeZ = originZ + 64.0f;
        float dx = aimX - originX;
        float dy = aimY - originY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 60.0f) return false;

        float dz = aimZ - eyeZ;
        float v2 = initialSpeed * initialSpeed;
        float disc = (v2 * v2) - gravity * (gravity * dist2D * dist2D + 2.0f * dz * v2);
        if (disc < 0f) return false;

        float tanAlpha = (v2 - MathF.Sqrt(disc)) / (gravity * dist2D);
        float alphaRad = MathF.Atan(tanAlpha);
        float desiredEffectivePitchDeg = -(alphaRad * (180.0f / MathF.PI));
        float pitchDeg = desiredEffectivePitchDeg - ContextualFireLaunchPitchBiasDeg;
        if (pitchDeg < ContextualFireMinPitchDeg || pitchDeg > ContextualFireMaxPitchDeg)
            return false;

        float cosA = MathF.Cos(alphaRad);
        if (cosA <= 0.1f) return false;

        float tFlight = dist2D / (initialSpeed * cosA);
        if (!float.IsFinite(tFlight) || tFlight <= 0.05f || tFlight > 4.5f)
            return false;

        throwYaw = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
        throwPitch = pitchDeg;
        float aimPitchRad = pitchDeg * (MathF.PI / 180.0f);
        lookX = aimX;
        lookY = aimY;
        lookZ = eyeZ - MathF.Tan(aimPitchRad) * dist2D;
        flightTimeSec = tFlight;
        return true;
    }

    /// <summary>
    /// UTL-01: Verifica obstrução ao longo de todo o arco parabólico em 6 segmentos de corda
    /// (t em [0, 0.78 * flightTimeSec]) usando o raytrace nativo injetado.
    /// Retorna false somente quando algum segmento confirmar colisão; quando o checker for nulo
    /// ou inconclusivo, retorna true para não mascarar falta de serviço de trace.
    /// </summary>
    public static bool IsContextualParabolicArcClear(
        float eyeX,
        float eyeY,
        float eyeZ,
        float throwYawDeg,
        float throwPitchDeg,
        float flightTimeSec,
        Func<float, float, float, float, float, float, bool?>? rayBlockedChecker,
        int segments = 6,
        float initialSpeed = ContextualFireInitialSpeedUnitsPerSec,
        float gravity = ContextualFireGravityUnitsPerSec2)
    {
        if (rayBlockedChecker == null || flightTimeSec <= 0.05f || segments < 1)
            return true;

        float yawRad = throwYawDeg * (MathF.PI / 180.0f);
        float effectivePitchDeg = Math.Clamp(throwPitchDeg + ContextualFireLaunchPitchBiasDeg, -89.0f, 89.0f);
        float alphaRad = -effectivePitchDeg * (MathF.PI / 180.0f);
        float vHoriz = initialSpeed * MathF.Cos(alphaRad);
        float vZ = initialSpeed * MathF.Sin(alphaRad);
        float cosY = MathF.Cos(yawRad);
        float sinY = MathF.Sin(yawRad);
        float tMax = flightTimeSec * 0.78f;

        float prevX = eyeX, prevY = eyeY, prevZ = eyeZ;
        for (int i = 1; i <= segments; i++)
        {
            float t = tMax * ((float)i / segments);
            float distH = vHoriz * t;
            float nextX = eyeX + cosY * distH;
            float nextY = eyeY + sinY * distH;
            float nextZ = eyeZ + vZ * t - 0.5f * gravity * t * t;
            bool? blocked = rayBlockedChecker(prevX, prevY, prevZ, nextX, nextY, nextZ);
            if (blocked == true)
                return false;
            prevX = nextX;
            prevY = nextY;
            prevZ = nextZ;
        }
        return true;
    }

    public static bool TryPredictBallisticLanding2D(
        float eyeX,
        float eyeY,
        float eyeZ,
        float throwYawDeg,
        float throwPitchDeg,
        float targetZ,
        out float landX,
        out float landY,
        out float flightTimeSec,
        float initialSpeed = ContextualFireInitialSpeedUnitsPerSec,
        float gravity = ContextualFireGravityUnitsPerSec2)
    {
        landX = eyeX;
        landY = eyeY;
        flightTimeSec = 0f;
        float effectivePitchDeg = Math.Clamp(throwPitchDeg + ContextualFireLaunchPitchBiasDeg, -89.0f, 89.0f);
        float alphaRad = -effectivePitchDeg * (MathF.PI / 180.0f);
        float vZ = initialSpeed * MathF.Sin(alphaRad);
        float vH = initialSpeed * MathF.Cos(alphaRad);
        float dz = eyeZ - targetZ;
        float disc = vZ * vZ + 2.0f * gravity * dz;
        if (disc < 0f || vH <= 1f) return false;
        float t = (vZ + MathF.Sqrt(disc)) / gravity;
        if (!float.IsFinite(t) || t <= 0.05f || t > 5.0f) return false;
        float yawRad = throwYawDeg * (MathF.PI / 180.0f);
        landX = eyeX + MathF.Cos(yawRad) * vH * t;
        landY = eyeY + MathF.Sin(yawRad) * vH * t;
        flightTimeSec = t;
        return true;
    }

    /// <summary>
    /// TAC-03 / utask_19_97: Detecta se o lançador de uma flashbang contextual está em LOS direta aberta
    /// (sem cobertura sólida entre olho e alvo) a curta/média distância, onde sacar a flash causa auto-cegueira/morte.
    /// Retorna false quando não há checker de oclusão (mantém fail-safe existente) ou quando há parede cobrindo o lançador.
    /// </summary>
    public static bool IsContextualFlashThrowerExposedOpenLos(
        float originX,
        float originY,
        float originZ,
        float aimX,
        float aimY,
        float aimZ,
        Func<float, float, float, float, float, float, bool?>? wallOcclusionChecker)
    {
        if (wallOcclusionChecker == null) return false;
        float dx = aimX - originX;
        float dy = aimY - originY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D > 1150.0f) return false;
        bool? occluded = wallOcclusionChecker(originX, originY, originZ + 64.0f, aimX, aimY, aimZ + 48.0f);
        return occluded == false;
    }

    public static bool HasAllyWithinRicochetRadius(
        float originX,
        float originY,
        IReadOnlyList<FlashAllyStateSnapshot> teammates,
        int throwerSlot,
        CsTeam team,
        float radiusUnits = ContextualFlashRicochetFailSafeRadiusUnits)
    {
        float rSq = radiusUnits * radiusUnits;
        foreach (var a in teammates)
        {
            if (a.Team != team || a.Slot == throwerSlot) continue;
            float dx = a.OriginX - originX;
            float dy = a.OriginY - originY;
            if ((dx * dx + dy * dy) <= rSq) return true;
        }
        return false;
    }

    public static bool HasValidGeometricTargetForFlashGate(
        bool isLineupTask,
        string? targetSectorId,
        float? intendedTargetX,
        float? intendedTargetY,
        float? intendedTargetZ)
    {
        return isLineupTask
            || !string.IsNullOrWhiteSpace(targetSectorId)
            || (intendedTargetX.HasValue && intendedTargetY.HasValue && intendedTargetZ.HasValue);
    }

    public static bool HasAllyInRicochetDangerZone(
        float originX,
        float originY,
        float aimX,
        float aimY,
        IReadOnlyList<FlashAllyStateSnapshot> teammates,
        int throwerSlot,
        CsTeam team,
        float hardRadialUnits = ContextualFlashHardRadialFailSafeUnits,
        float forwardHemisphereRadiusUnits = ContextualFlashRicochetFailSafeRadiusUnits,
        float forwardDotThreshold = ContextualFlashForwardHemisphereDotThreshold)
    {
        float adx = aimX - originX;
        float ady = aimY - originY;
        float aLen = MathF.Sqrt(adx * adx + ady * ady);
        float dirX = aLen > 1e-3f ? adx / aLen : 1f;
        float dirY = aLen > 1e-3f ? ady / aLen : 0f;
        float hardRSq = hardRadialUnits * hardRadialUnits;
        float fwdRSq = forwardHemisphereRadiusUnits * forwardHemisphereRadiusUnits;

        foreach (var a in teammates)
        {
            if (a.Team != team || a.Slot == throwerSlot) continue;
            float dx = a.OriginX - originX;
            float dy = a.OriginY - originY;
            float dSq = dx * dx + dy * dy;
            if (dSq <= hardRSq) return true;
            if (dSq <= fwdRSq)
            {
                float d = MathF.Sqrt(dSq);
                float dot = (dx / d) * dirX + (dy / d) * dirY;
                if (dot > forwardDotThreshold) return true;
            }
        }
        return false;
    }

    public static bool EvaluateContextualFlashPhysicalGuards(
        float originX,
        float originY,
        float originZ,
        float aimX,
        float aimY,
        float aimZ,
        float? navDistanceUnits,
        bool hasNavProvider,
        bool hasReliableWallOcclusion,
        IReadOnlyList<FlashAllyStateSnapshot>? teammates,
        int throwerSlot,
        CsTeam team,
        out string rejectReason)
    {
        float dx = aimX - originX;
        float dy = aimY - originY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float dz = MathF.Abs(aimZ - originZ);

        if (dist2D < ContextualFlashMinRangeUnits || dist2D > ContextualFlashMaxRangeUnits || dz > ContextualFlashMaxDzUnits)
        {
            rejectReason = "FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE";
            return false;
        }

        if (!hasReliableWallOcclusion && (hasNavProvider || navDistanceUnits.HasValue))
        {
            if (!navDistanceUnits.HasValue || navDistanceUnits.Value > (dist2D * 1.30f + 120.0f))
            {
                rejectReason = "FLASH_CONTEXTUAL_WALL_DETOUR_BLOCKED";
                return false;
            }
        }

        if (!hasReliableWallOcclusion && teammates != null &&
            HasAllyInRicochetDangerZone(originX, originY, aimX, aimY, teammates, throwerSlot, team))
        {
            rejectReason = "FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE";
            return false;
        }

        rejectReason = string.Empty;
        return true;
    }

    public Action<int, CsTeam, float, float, float, float, float, string>? OnContextualFlashWarning { get; set; }
    public Func<CsTeam, (int? EntrySlot, int? TraderSlot)>? GetExecuteEntryTraderSlots { get; set; }
    public string BuildDllSha256 { get; set; } = string.Empty;
    public const int MaxHeContextualAuditEntries = 512;
    public const int MaxFlashContextualAuditEntries = 256;

    public FlashSafetyPolicy FlashSafety { get; } = new();
    /// <summary>
    /// Callback de ray-trace nativo (CS2 Trace.TraceEndShape): retorna true somente quando parede/prop sólido
    /// bloqueia os primeiros ~180u da trajetória de lançamento contextual (flash/HE).
    /// </summary>
    public Func<float, float, float, float, float, float, bool?>? TryCheckContextualLaunchRayBlocked { get; set; }
    public TacticalUtilityTuningConfig Tuning { get; set; } = TacticalUtilityTuningConfig.Default;
    public Func<int, CsTeam, IReadOnlyList<FlashAllyStateSnapshot>>? GetTeammatesFlashSnapshot { get; set; }
    public Func<CsTeam, float, IReadOnlyList<PerceptionAndIntelService.KnownLegitimateThreat>>? GetKnownEnemyThreatsForTeam { get; set; }
    public Func<int, (string AssignedSite, bool IsAnchor, bool IsEntry)>? GetBotTacticalContext { get; set; }
    public Func<float, float, float, float, float, float, float?>? NavDistanceProvider { get; set; }
    public Action<PendingUtilityAssignment>? OnPendingTaskAccepted { get; set; }
    public Action<int>? OnPendingTaskReleased { get; set; }
    // T6: Callbacks causais do ciclo de vida de tarefas (TaskId, ReservationId, Slot, ...)
    public Action<string, string, int, string, float>? OnTaskThrowConfirmed { get; set; }
    public Action<string, string, int, string, UtilityThrowRejectionReason, string, float>? OnTaskCancelled { get; set; }
    public Action<string, string, string, int, int, float, float, float, float>? OnTaskDetonationLinked { get; set; }
    /// <summary>OBS-01: Callback leve (stage, slot, team, correlationId, actionKind, status, detail, now).</summary>
    public Action<string, int, string, string, string, string, string, float>? OnUtilityDecisionTrace { get; set; }

    public bool TryGetActiveTaskIdentifiers(int slot, out string taskId, out string reservationId)
    {
        if (_activeBySlot.TryGetValue(slot, out var task))
        {
            taskId = task.TaskId;
            reservationId = task.ReservationId;
            return true;
        }
        taskId = string.Empty;
        reservationId = string.Empty;
        return false;
    }
    public Action<int, CsTeam, string, string, string>? OnConfirmedThrowChat { get; set; }
    public Func<IReadOnlyList<object>>? GetPostPlantMolotovAuditRecords { get; set; }
    public string LastDetDiag { get; private set; } = string.Empty;
    private string _lastResetDiag = "never";
    public int PendingDetonationCount { get { lock (_gate) return _pendingDetonations.Count; } }

    public void SetMapProfileManager(MapProfileManager? manager)
    {
        _mapProfileManager = manager;
    }

    public void RecordReassignment(bool succeeded)
    {
        Interlocked.Increment(ref _reassignmentsTriggered);
        if (succeeded) Interlocked.Increment(ref _reassignmentsSucceeded);
    }

    public void RecordReassignmentAttempt(DeathReassignmentAuditRecord record)
    {
        Interlocked.Increment(ref _reassignmentsTriggered);
        if (record.HandoffEnqueued) Interlocked.Increment(ref _reassignmentsSucceeded);
        lock (_gate)
        {
            if (_reassignmentRecords.Count < 128) _reassignmentRecords.Add(record);
        }
    }

    private void RecordOpportunityDecision(
        float now,
        string side,
        string utilityKind,
        string lineupId,
        string targetSectorId,
        string activeStrategy,
        int? botSlot,
        string botRole,
        bool hasInventory,
        float? etaSeconds,
        bool flashSafetyApproved,
        string decision,
        string category,
        string detail)
    {
        string key = $"{side}:{utilityKind}:{category}";
        _opportunityCounts.AddOrUpdate(key, 1, (_, c) => c + 1);
        lock (_gate)
        {
            if (_opportunitySamples.Count < 256)
            {
                _opportunitySamples.Add(new UtilityOpportunitySample(
                    MathF.Round(now, 2), _runtime.CurrentRoundId, side, utilityKind, lineupId, targetSectorId,
                    activeStrategy, botSlot, botRole, hasInventory,
                    etaSeconds.HasValue ? MathF.Round(etaSeconds.Value, 2) : null,
                    flashSafetyApproved, decision, category, detail));
            }
        }
    }

    private static string MapViabilityReasonToOpportunityCategory(string reasonCode, string flashReason)
    {
        if (reasonCode.Contains("INVENTORY", StringComparison.OrdinalIgnoreCase)) return "NO_INVENTORY";
        if (reasonCode.Contains("OCCLUSION", StringComparison.OrdinalIgnoreCase) ||
            flashReason.Contains("OCCLUSION", StringComparison.OrdinalIgnoreCase)) return "NO_RELIABLE_OCCLUSION";
        if (reasonCode.Contains("FLASH", StringComparison.OrdinalIgnoreCase)) return "FLASH_SAFETY_BLOCKED";
        if (reasonCode.Contains("OBJECTIVE", StringComparison.OrdinalIgnoreCase)) return "OBJECTIVE_PRIORITY";
        if (reasonCode.Contains("COMBAT", StringComparison.OrdinalIgnoreCase)) return "COMBAT_PRIORITY";
        if (reasonCode.Contains("ETA", StringComparison.OrdinalIgnoreCase) ||
            reasonCode.Contains("DEADLINE", StringComparison.OrdinalIgnoreCase)) return "TIMING_EXPIRED";
        return "OTHER";
    }

    public UtilityLineupTaskCoordinator(
        DeterministicUtilityThrowCoordinator throwCoordinator,
        UtilityLifecycleTracker lifecycleTracker,
        UtilityLineupCatalog catalog,
        MapProfileManager? mapProfileManager,
        IUtilityTaskRuntimeAdapter runtime)
    {
        _throwCoordinator = throwCoordinator;
        _lifecycleTracker = lifecycleTracker;
        _catalog = catalog;
        _mapProfileManager = mapProfileManager;
        _runtime = runtime;
        foreach (UtilityThrowRejectionReason r in Enum.GetValues<UtilityThrowRejectionReason>())
        {
            _rejectionsByReason[r] = 0;
        }
    }

    public bool IsSlotActive(int slot) => _activeBySlot.ContainsKey(slot);

    public void RecordArbitratorDiag(int slot, string info)
    {
        if (_activeBySlot.TryGetValue(slot, out var t))
        {
            t.LastBlockReason = info;
        }
    }

    public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) =>
        _runtime.IsSlotObjectiveOrLeaseLocked(slot, out lockReason);

    public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav) =>
        _runtime.IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav);

    public bool IsSlotLockedForUtilityLineup(int slot, out string lockReason, bool allowRetakeApproachCriticalNav = false) =>
        _runtime.IsSlotLockedForUtilityLineup(slot, out lockReason, allowRetakeApproachCriticalNav);

    public bool IsSlotBrakingOrThrowing(int slot)
    {
        if (!_activeBySlot.TryGetValue(slot, out var task)) return false;
        return task.Stage is UtilityTaskStage.DeceleratingAndStabilizing
            or UtilityTaskStage.ExecutingReplay
            or UtilityTaskStage.RestoringAndContinuing;
    }

    public UtilityTaskStage? GetSlotStage(int slot)
    {
        return _activeBySlot.TryGetValue(slot, out var task) ? task.Stage : null;
    }

    public UtilityTaskTraceRecord? GetLatestTraceForTask(string taskId)
    {
        lock (_gate)
        {
            return _completedTraces.LastOrDefault(t => t.TaskId == taskId)
                   ?? _activeBySlot.Values.FirstOrDefault(a => a.TaskId == taskId)?.Trace;
        }
    }

    public void ResetForRound()
    {
        foreach (int slot in _activeBySlot.Keys.ToArray())
        {
            CancelTaskForSlot(slot, UtilityThrowRejectionReason.OTHER, "RoundEndReset", restoreNav: false);
        }
        _lineupCooldownUntil.Clear();
        _slotObjectiveBackoffUntil.Clear();
        _slotLineupBackoffUntil.Clear();
        _activeAntiFlashTurnAways.Clear();
        _lastScheduleTime = -999f;
        lock (_gate)
        {
            // Frente B: NÃO limpar _heContextualEvaluations e _flashContextualRecords no ResetForRound()
            // para preservar o histórico detalhado da partida inteira (buffer FIFO limitado).
            foreach (var obs in _pendingContinuity)
            {
                if (obs.Trace.ContinuityStatus == "OBSERVING_POST_RESTORE_MOVEMENT")
                {
                    string cls = obs.MaxMoved2D >= PhysicalMovementConfirmedThresholdUnits
                        ? "MOVEMENT_OBSERVED"
                        : (obs.Trace.LegitimateHoldObserved ? "LEGITIMATE_HOLD" : "INSUFFICIENT_OBSERVATION");
                    obs.Trace.ContinuityClassification = cls;
                    obs.Trace.ContinuityStatus = cls;
                    _continuityClassCounts.AddOrUpdate(cls, 1, (_, c) => c + 1);
                    if (cls == "MOVEMENT_OBSERVED")
                    {
                        obs.Trace.PhysicalMovementObserved = true;
                        Interlocked.Increment(ref _physicalMovementObservedCount);
                    }
                }
            }
            _pendingContinuity.Clear();
            foreach (var cObs in _pendingCancelWeaponObs)
            {
                if (cObs.Audit.FinalStatus is "OBSERVING" or "OBSERVING_EQUIPPED_DEPLOYING")
                {
                    cObs.Audit.DeployDelayClassification = "ROUND_END_RESET";
                    cObs.Audit.FinalStatus = "CANCELLED_ROUND_END_RESET";
                    SetCancelContinuityStatusIfEligible(cObs.Trace, "CANCELLED_ROUND_END_RESET");
                }
            }
            _pendingCancelWeaponObs.Clear();
            _pendingDetonations.Clear();
            _seenTaskDetonationEntities.Clear();
            _lastResetDiag = $"Reset@{_runtime.CurrentServerTime:F2}";
            LastDetDiag = _lastResetDiag;
        }
    }

    public void ResetMatchMetrics()
    {
        ResetForRound();
        lock (_gate)
        {
            _completedTraces.Clear();
            _unattributedDetonations.Clear();
            _opportunitySamples.Clear();
            _reassignmentRecords.Clear();
            _heContextualEvaluations.Clear();
            _flashContextualRecords.Clear();
            _heContextualBlocksByReason.Clear();
            _continuityClassCounts.Clear();
            _opportunityCounts.Clear();
            _filteredInviableByReason.Clear();
            _rejectionsByReason.Clear();
            _heContextualEvaluationsTotal = 0;
            _heContextualApprovedTotal = 0;
            _heContextualBlockedTotal = 0;
            _unattributedDetonationsCount = 0;
            _candidatesEvaluated = 0;
            _tasksPlanned = 0;
            _tasksAccepted = 0;
            _standSpotArrivals = 0;
            _stabilizedReadyCount = 0;
            _throwsStarted = 0;
            _throwsConfirmed = 0;
            _detonationsConfirmed = 0;
            _tacticalEffectsVerified = 0;
            _legitimateCancellations = 0;
            _continuityResumedCount = 0;
            _controlResumedCount = 0;
            _physicalMovementObservedCount = 0;
            _reassignmentsTriggered = 0;
            _reassignmentsSucceeded = 0;
            _antiFlashTurnAwayCount = 0;
        }
        FlashSafety.ResetMetrics();
    }

    public bool TryEnqueueLineupTask(
        int slot,
        UtilityLineupEntry lineup,
        string callerSource,
        out string taskId,
        out UtilityThrowRejectionReason rejectCategory,
        out string rejectDetail,
        float? continuationX = null,
        float? continuationY = null,
        float? continuationZ = null,
        float navigationTimeoutSeconds = DefaultNavigationTimeoutSeconds,
        bool ignoreSectorCooldown = false,
        bool isInternalContextAllowed = false)
    {
        taskId = string.Empty;
        Interlocked.Increment(ref _tasksPlanned);
        float now = _runtime.CurrentServerTime;

        if (!lineup.Enabled || !string.Equals(lineup.DataNature, "REAL_VALIDATED", StringComparison.OrdinalIgnoreCase))
        {
            return RejectTask(slot, "", 0, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OTHER, "LineupDisabledOrUnvalidated", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.IsSlotAlive(slot, out string botName, out CsTeam team, out bool enemyVisible))
        {
            return RejectTask(slot, botName, 0, lineup.LineupId, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "BotInvalidOrDead", out rejectCategory, out rejectDetail);
        }

        int weaponDef = ResolveDefIndex(lineup.UtilityKind, team);
        if (!_runtime.IsTeamControlled(team))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, "TeamNotControlledByCsBot", out rejectCategory, out rejectDetail);
        }

        if (_slotObjectiveBackoffUntil.TryGetValue(slot, out float objBackoffUntil) && now < objBackoffUntil)
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, $"SlotObjectiveBackoffActive({objBackoffUntil - now:F1}s)", out rejectCategory, out rejectDetail);
        }

        if (_slotLineupBackoffUntil.TryGetValue((slot, lineup.LineupId), out float slBackoffUntil) && now < slBackoffUntil)
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, $"SlotLineupBackoffActive({slBackoffUntil - now:F1}s)", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.TryAuthorizeWeaponWriter(slot, "UTILITY_TASK_COORDINATOR"))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, "V4WeaponWriterBlocked", out rejectCategory, out rejectDetail);
        }

        if (_runtime.IsSlotLockedForUtilityLineup(slot, out string lockReason))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, lockReason, out rejectCategory, out rejectDetail);
        }

        if (enemyVisible)
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeTask", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.HasUtilityDefInInventory(slot, weaponDef))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.INVENTORY_MISSING, "UtilityMissingFromInventory", out rejectCategory, out rejectDetail);
        }

        if (_activeBySlot.ContainsKey(slot) || _throwCoordinator.IsSlotActive(slot))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.REPLAY_PRECONDITION, "SlotThrowAlreadyActive", out rejectCategory, out rejectDetail);
        }

        if (!ignoreSectorCooldown)
        {
            if (_lineupCooldownUntil.TryGetValue((team, lineup.LineupId), out float cdUntil) && now < cdUntil)
            {
                return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OTHER, "LineupCooldownActive", out rejectCategory, out rejectDetail);
            }
            if (!string.IsNullOrEmpty(lineup.TargetSectorId) &&
                _lifecycleTracker.IsSectorBlockedByOwnOrActiveUtility(lineup.TargetSectorId, team, now, lineup.UtilityKind))
            {
                return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OTHER, "SectorAlreadyCovered", out rejectCategory, out rejectDetail);
            }
        }

        if (!_runtime.TryReadPhysicalSnapshot(slot, out var startSnap))
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "PhysicalSnapshotUnavailable", out rejectCategory, out rejectDetail);
        }

        float dx = lineup.ThrowOriginX - startSnap.OriginX;
        float dy = lineup.ThrowOriginY - startSnap.OriginY;
        float dz = lineup.ThrowOriginZ - startSnap.OriginZ;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float arrivalRadius = string.Equals(lineup.LineupId, "tr_b_market_smoke_from_apps", StringComparison.OrdinalIgnoreCase)
            ? Math.Clamp(lineup.OriginToleranceUnits * 0.18f, 16.0f, 22.0f)
            : Math.Clamp(lineup.OriginToleranceUnits * 0.25f, 18.0f, 34.0f);

        string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(lineup.UtilityKind);
        FlashSafetyEvaluation? preFlashEval = null;
        if (normKind == "flashbang")
        {
            var teammates = GetTeammatesFlashSnapshot?.Invoke(slot, team);
            preFlashEval = FlashSafety.Evaluate(
                slot, team,
                hasValidGeometricTarget: !string.IsNullOrWhiteSpace(lineup.TargetSectorId),
                lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ,
                lineup.ThrowPitch, lineup.ThrowYaw,
                string.IsNullOrWhiteSpace(lineup.ThrowType) ? "STAND" : lineup.ThrowType,
                teammates ?? Array.Empty<FlashAllyStateSnapshot>(),
                isPreValidatedLineup: true,
                callerContext: "Gate1_EnqueueLineup",
                lineupId: lineup.LineupId);
            if (!preFlashEval.Approved)
            {
                _filteredInviableByReason.AddOrUpdate(preFlashEval.ReasonCode, 1, (_, c) => c + 1);
                return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OTHER, preFlashEval.ReasonCode, out rejectCategory, out rejectDetail, startSnap, dist2D);
            }
        }

        var reservation = _lifecycleTracker.TryClaimReservation(
            slot,
            team,
            normKind,
            string.IsNullOrEmpty(lineup.TargetSectorId) ? normKind : lineup.TargetSectorId,
            now,
            ttlSeconds: navigationTimeoutSeconds + 5.0f);
        if (reservation == null)
        {
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.OTHER, "SectorReservationBusy", out rejectCategory, out rejectDetail, startSnap, dist2D);
        }

        var (lookX, lookY, lookZ) = UtilityLineupCatalog.ComputeAimPointFromAngles(
            lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ + 64f,
            lineup.ThrowPitch, lineup.ThrowYaw, 600f);

        taskId = $"utask_{_runtime.CurrentRoundId}_{Interlocked.Increment(ref _seq)}";
        bool alreadyAtSpot = dist2D <= arrivalRadius && MathF.Abs(dz) <= 64.0f;
        var initialStage = alreadyAtSpot ? UtilityTaskStage.DeceleratingAndStabilizing : UtilityTaskStage.NavigatingToStandSpot;

        var trace = new UtilityTaskTraceRecord
        {
            TaskId = taskId,
            RoundId = _runtime.CurrentRoundId,
            Slot = slot,
            BotName = botName,
            Side = team == CsTeam.CounterTerrorist ? "CT" : "TR",
            UtilityKind = normKind,
            WeaponDefIndex = weaponDef,
            LineupId = lineup.LineupId,
            TargetSectorId = lineup.TargetSectorId,
            TargetSite = lineup.TargetSite,
            CallerSource = callerSource,
            IsLineupTask = true,
            StartOrigin = new[] { MathF.Round(startSnap.OriginX, 1), MathF.Round(startSnap.OriginY, 1), MathF.Round(startSnap.OriginZ, 1) },
            StandSpotOrigin = new[] { MathF.Round(lineup.ThrowOriginX, 1), MathF.Round(lineup.ThrowOriginY, 1), MathF.Round(lineup.ThrowOriginZ, 1) },
            ArrivedAtStandSpot = alreadyAtSpot,
            ArrivalError2D = alreadyAtSpot ? MathF.Round(dist2D, 1) : null,
            WalkedDistance2D = alreadyAtSpot ? 0f : 0f,
            CreatedAt = now
        };

        var preNav = _runtime.CapturePreNavSnapshot(slot);
        var active = new ActiveUtilityTask
        {
            TaskId = taskId,
            ReservationId = reservation.ReservationId,
            RoundId = _runtime.CurrentRoundId,
            Slot = slot,
            BotName = botName,
            Team = team,
            WeaponDefIndex = weaponDef,
            UtilityKind = normKind,
            Lineup = lineup,
            SyntheticEvalEntry = lineup,
            TargetSectorId = lineup.TargetSectorId,
            TargetSite = lineup.TargetSite,
            CallerSource = callerSource,
            IsLineupTask = true,
            IsInternalContextAllowed = isInternalContextAllowed,
            StandX = lineup.ThrowOriginX,
            StandY = lineup.ThrowOriginY,
            StandZ = lineup.ThrowOriginZ,
            ArrivalRadius2D = arrivalRadius,
            OriginToleranceUnits = lineup.OriginToleranceUnits,
            ThrowPitch = lineup.ThrowPitch,
            ThrowYaw = lineup.ThrowYaw,
            ThrowType = string.IsNullOrWhiteSpace(lineup.ThrowType) ? "STAND" : lineup.ThrowType,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            NavigationTimeoutSeconds = navigationTimeoutSeconds,
            StabilizationTimeoutSeconds = LineupStabilizationTimeoutSeconds,
            ContinuationX = continuationX,
            ContinuationY = continuationY,
            ContinuationZ = continuationZ,
            PreNav = preNav,
            Stage = initialStage,
            StageStartedAt = now,
            CreatedAt = now,
            StartX = startSnap.OriginX,
            StartY = startSnap.OriginY,
            BestDist2D = dist2D,
            LastProgressAt = now,
            PreThrowFlashEval = preFlashEval,
            Trace = trace
        };

        if (!_activeBySlot.TryAdd(slot, active))
        {
            _lifecycleTracker.CancelReservation(reservation.ReservationId, "TaskSlotRace");
            return RejectTask(slot, botName, weaponDef, lineup.LineupId, callerSource, UtilityThrowRejectionReason.REPLAY_PRECONDITION, "SlotThrowAlreadyActive", out rejectCategory, out rejectDetail, startSnap, dist2D);
        }

        Interlocked.Increment(ref _tasksAccepted);
        OnPendingTaskAccepted?.Invoke(new PendingUtilityAssignment(
            reservation.ReservationId,
            slot,
            team,
            normKind,
            string.IsNullOrEmpty(lineup.TargetSectorId) ? normKind : lineup.TargetSectorId,
            ReassignAttempts: 0,
            AssignedAt: now));
        if (alreadyAtSpot)
        {
            Interlocked.Increment(ref _standSpotArrivals);
        }
        else
        {
            _runtime.PublishStandSpotNavigation(slot, active.StandX, active.StandY, active.StandZ, lookX, lookY, lookZ, hurry: true);
        }

        if (!ignoreSectorCooldown)
        {
            _lineupCooldownUntil[(team, lineup.LineupId)] = now + LineupCooldownPerRoundSeconds;
        }

        OnUtilityDecisionTrace?.Invoke("DECISION", slot, team == CsTeam.CounterTerrorist ? "CT" : "TR", taskId, $"Lineup:{normKind}", "ENQUEUED", $"{callerSource}:{lineup.LineupId}", now);
        OnUtilityDecisionTrace?.Invoke("INTENT", slot, team == CsTeam.CounterTerrorist ? "CT" : "TR", taskId, $"Lineup:{normKind}", alreadyAtSpot ? "READY_TO_THROW" : "STANDSPOT_NAV", $"{callerSource}:{lineup.LineupId}", now);
        rejectCategory = default;
        rejectDetail = string.Empty;
        return true;
    }

    public bool TryEnqueueContextualThrowTask(
        int slot,
        int weaponDefIndex,
        float? aimX,
        float? aimY,
        float? aimZ,
        string callerSource,
        out string taskId,
        out UtilityThrowRejectionReason rejectCategory,
        out string rejectDetail)
    {
        taskId = string.Empty;
        float now = _runtime.CurrentServerTime;
        string utilKind = BotLocomotionDriver.DefIndexToUtilityKind(weaponDefIndex);

        // Frente 2: elimina definitivamente fallback de flashbang contextual sem alvo geométrico (aimX == null).
        if (utilKind == "flashbang" && (!aimX.HasValue || !aimY.HasValue || !aimZ.HasValue))
        {
            Interlocked.Increment(ref _tasksPlanned);
            _filteredInviableByReason.AddOrUpdate("FLASH_MISSING_GEOMETRIC_TARGET", 1, (_, c) => c + 1);
            return RejectTask(slot, "", weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER, "FLASH_MISSING_GEOMETRIC_TARGET", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.IsSlotAlive(slot, out string botName, out CsTeam team, out bool enemyVisible))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "BotInvalidOrDead", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.IsTeamControlled(team))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, "TeamNotControlledByCsBot", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.TryAuthorizeWeaponWriter(slot, "BOT_LOCOMOTION_THROW_GRENADE"))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, "V4WeaponWriterBlocked", out rejectCategory, out rejectDetail);
        }

        bool allowRetakeApproachCriticalNav = callerSource is "CtRetakeHE" or "CtRetakeFlash";
        if (_runtime.IsSlotLockedForUtilityLineup(slot, out string lockReason, allowRetakeApproachCriticalNav))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OBJECTIVE_LOCK, lockReason, out rejectCategory, out rejectDetail);
        }

        if (enemyVisible)
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeThrow", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.HasUtilityDefInInventory(slot, weaponDefIndex))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.INVENTORY_MISSING, "UtilityMissingFromInventory", out rejectCategory, out rejectDetail);
        }

        if (!_runtime.TryReadPhysicalSnapshot(slot, out var snap))
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "PhysicalSnapshotUnavailable", out rejectCategory, out rejectDetail);
        }

        // F1 (util_13_71): nunca inicia replay de arremesso contextual em pé dentro de área de agachar (ex.: Vents CT flags=0x10000).
        if (NavMeshGraph.Default?.IsPointInCrouchNavArea(snap.OriginX, snap.OriginY, snap.OriginZ) == true)
        {
            Interlocked.Increment(ref _tasksPlanned);
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "ContextualThrowInCrouchNavArea", out rejectCategory, out rejectDetail, snap);
        }

        string targetSectorId = string.Empty;
        ResolvedSite resolvedSite = ResolvedSite.Unknown;
        if (aimX.HasValue && aimY.HasValue && aimZ.HasValue)
        {
            var cp = _mapProfileManager?.FindChokepointAt(aimX.Value, aimY.Value, aimZ.Value);
            targetSectorId = cp?.Id ?? string.Empty;
            if (cp != null) resolvedSite = MapSiteResolver.ResolveSiteCodeOnly(cp.AssociatedBomb);
        }

        string mapName = _mapProfileManager?.CurrentProfile?.MapName ?? "de_mirage";
        var lineup = _catalog.FindBestLineup(
            mapName, team, utilKind, resolvedSite, targetSectorId,
            snap.OriginX, snap.OriginY, snap.OriginZ,
            maxOriginDistance: 650f);

        if (lineup != null)
        {
            // Promove sem dupla contagem de _tasksPlanned (TryEnqueueLineupTask incrementa exatamente uma vez).
            return TryEnqueueLineupTask(
                slot,
                lineup,
                callerSource,
                out taskId,
                out rejectCategory,
                out rejectDetail);
        }

        Interlocked.Increment(ref _tasksPlanned);

        if (_activeBySlot.ContainsKey(slot) || _throwCoordinator.IsSlotActive(slot))
        {
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.REPLAY_PRECONDITION, "SlotThrowAlreadyActive", out rejectCategory, out rejectDetail, snap);
        }

        if (!string.IsNullOrEmpty(targetSectorId) &&
            _lifecycleTracker.IsSectorBlockedByOwnOrActiveUtility(targetSectorId, team, now, utilKind))
        {
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER, "SectorAlreadyCovered", out rejectCategory, out rejectDetail, snap);
        }

        float eyeX = snap.OriginX;
        float eyeY = snap.OriginY;
        float eyeZ = snap.OriginZ + 64.0f;
        float throwYaw;
        float throwPitch;
        float lookX;
        float lookY;
        float lookZ;

        float fireFlightTimeSec = 0f;
        if (aimX.HasValue && aimY.HasValue && aimZ.HasValue)
        {
            if (utilKind == "molotov")
            {
                if (!TrySolveContextualFireBallisticAngles(
                        eyeX, eyeY, snap.OriginZ,
                        aimX.Value, aimY.Value, aimZ.Value,
                        out throwYaw, out throwPitch, out lookX, out lookY, out lookZ, out fireFlightTimeSec))
                {
                    _filteredInviableByReason.AddOrUpdate("OUT_OF_BALLISTIC_RANGE", 1, (_, c) => c + 1);
                    RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "OUT_OF_BALLISTIC_RANGE", "OUT_OF_BALLISTIC_RANGE");
                    return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID,
                        "OUT_OF_BALLISTIC_RANGE", out rejectCategory, out rejectDetail, snap);
                }
            }
            else
            {
                ComputeContextualParabolicAngles(
                    eyeX, eyeY, snap.OriginZ,
                    aimX.Value, aimY.Value, aimZ.Value,
                    out throwYaw, out throwPitch, out lookX, out lookY, out lookZ);
            }
        }
        else
        {
            float yawDeg = snap.Yaw;
            float yawRad = yawDeg * MathF.PI / 180f;
            lookX = eyeX + MathF.Cos(yawRad) * 450f;
            lookY = eyeY + MathF.Sin(yawRad) * 450f;
            lookZ = eyeZ + 240f;
            throwYaw = yawDeg;
            throwPitch = -MathF.Atan2(240f, 450f) * (180.0f / MathF.PI);
        }

        // Checagem física de parede/teto para flashbang/molotov/hegrenade contextuais via RayTrace nativo.
        // Para molotov/incgrenade (UTL-01), valida TODO o arco parabólico (6 segmentos, 0..78% do voo)
        // com tentativas de ajuste ±6° se ainda atingir dentro do raio do alvo (260u).
        // Para HE, se o arco inicial bater em teto baixo, testa 1 arco raso de fallback (-14°) antes de rejeitar.
        if (utilKind == "molotov" &&
            aimX.HasValue && aimY.HasValue && aimZ.HasValue &&
            TryCheckContextualLaunchRayBlocked != null)
        {
            bool arcClear = IsContextualParabolicArcClear(
                eyeX, eyeY, eyeZ, throwYaw, throwPitch, fireFlightTimeSec, TryCheckContextualLaunchRayBlocked, segments: 6);
            if (!arcClear)
            {
                float[] deltaPitches = { 6.0f, -6.0f };
                foreach (float dp in deltaPitches)
                {
                    float altPitch = Math.Clamp(throwPitch + dp, ContextualFireMinPitchDeg, ContextualFireMaxPitchDeg);
                    if (MathF.Abs(altPitch - throwPitch) <= 0.5f) continue;
                    if (!TryPredictBallisticLanding2D(eyeX, eyeY, eyeZ, throwYaw, altPitch, aimZ.Value,
                            out float altLandX, out float altLandY, out float altFlightT))
                        continue;
                    float errAlt = MathF.Sqrt((altLandX - aimX.Value) * (altLandX - aimX.Value) + (altLandY - aimY.Value) * (altLandY - aimY.Value));
                    if (errAlt <= 260.0f &&
                        IsContextualParabolicArcClear(eyeX, eyeY, eyeZ, throwYaw, altPitch, altFlightT, TryCheckContextualLaunchRayBlocked, segments: 6))
                    {
                        arcClear = true;
                        throwPitch = altPitch;
                        fireFlightTimeSec = altFlightT;
                        float dxM = aimX.Value - eyeX;
                        float dyM = aimY.Value - eyeY;
                        float distM2D = MathF.Max(1.0f, MathF.Sqrt(dxM * dxM + dyM * dyM));
                        lookZ = eyeZ - MathF.Tan(throwPitch * (MathF.PI / 180.0f)) * distM2D;
                        break;
                    }
                }
            }
            if (!arcClear)
            {
                _filteredInviableByReason.AddOrUpdate("CONTEXTUAL_THROW_WALL_OBSTRUCTION", 1, (_, c) => c + 1);
                RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "WALL_OBSTRUCTION", "CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID,
                    "CONTEXTUAL_THROW_WALL_OBSTRUCTION", out rejectCategory, out rejectDetail, snap);
            }
        }
        else if (utilKind is "flashbang" or "hegrenade" &&
            aimX.HasValue && aimY.HasValue && aimZ.HasValue &&
            TryCheckContextualLaunchRayBlocked != null)
        {
            float wallPitchRad = Math.Clamp(throwPitch, -38.0f, 35.0f) * (MathF.PI / 180.0f);
            float yawRad = throwYaw * (MathF.PI / 180.0f);
            float cosP = MathF.Cos(wallPitchRad);
            float dirX = MathF.Cos(yawRad) * cosP;
            float dirY = MathF.Sin(yawRad) * cosP;
            float dirZ = -MathF.Sin(wallPitchRad);
            const float checkLen = 140.0f;
            bool? launchBlocked = TryCheckContextualLaunchRayBlocked(
                eyeX, eyeY, eyeZ,
                eyeX + dirX * checkLen,
                eyeY + dirY * checkLen,
                eyeZ + dirZ * checkLen);
            if (launchBlocked == true && utilKind == "hegrenade")
            {
                float flatPitch = MathF.Max(throwPitch, -14.0f);
                if (flatPitch > throwPitch + 1.5f)
                {
                    float fPitchRad = Math.Clamp(flatPitch, -38.0f, 35.0f) * (MathF.PI / 180.0f);
                    float fCosP = MathF.Cos(fPitchRad);
                    bool? flatBlocked = TryCheckContextualLaunchRayBlocked(
                        eyeX, eyeY, eyeZ,
                        eyeX + MathF.Cos(yawRad) * fCosP * checkLen,
                        eyeY + MathF.Sin(yawRad) * fCosP * checkLen,
                        eyeZ - MathF.Sin(fPitchRad) * checkLen);
                    if (flatBlocked == false)
                    {
                        launchBlocked = false;
                        throwPitch = flatPitch;
                        float dxHeFlat = aimX.Value - eyeX;
                        float dyHeFlat = aimY.Value - eyeY;
                        float distHeFlat2D = MathF.Max(1.0f, MathF.Sqrt(dxHeFlat * dxHeFlat + dyHeFlat * dyHeFlat));
                        lookZ = eyeZ - MathF.Tan(throwPitch * (MathF.PI / 180.0f)) * distHeFlat2D;
                    }
                }
            }
            if (launchBlocked == true)
            {
                _filteredInviableByReason.AddOrUpdate("CONTEXTUAL_THROW_WALL_OBSTRUCTION", 1, (_, c) => c + 1);
                RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "WALL_OBSTRUCTION", "CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID,
                    "CONTEXTUAL_THROW_WALL_OBSTRUCTION", out rejectCategory, out rejectDetail, snap);
            }
        }

        ContextualHeEvaluation? preHeEval = null;
        if (utilKind == "hegrenade")
        {
            var heTeammates = GetTeammatesFlashSnapshot?.Invoke(slot, team);
            preHeEval = EvaluateContextualHe(
                slot, team, botName, callerSource,
                snap.OriginX, snap.OriginY, snap.OriginZ,
                aimX, aimY, aimZ,
                targetSectorId,
                throwPitch, throwYaw,
                heTeammates,
                informationConfidence: callerSource switch
                {
                    "ContextualLowHpFinisherHE" => 0.85f,
                    "CtRetakeHE" => 0.70f,
                    "CtAudioContainHE" => 0.65f,
                    "TrExecuteHE" => 0.68f,
                    _ => 0.60f
                },
                objectiveUrgency: callerSource == "CtRetakeHE" ? 0.55f : 0.25f,
                combatExposureRisk: enemyVisible ? 0.90f : 0.15f);
            if (!preHeEval.Approved)
            {
                _filteredInviableByReason.AddOrUpdate(preHeEval.ReasonCode, 1, (_, c) => c + 1);
                RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", preHeEval.ReasonCode, preHeEval.Detail);
                return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER,
                    preHeEval.ReasonCode, out rejectCategory, out rejectDetail, snap);
            }
            if (preHeEval.EffectiveThrowPitchDeg.HasValue &&
                MathF.Abs(preHeEval.EffectiveThrowPitchDeg.Value - throwPitch) > 0.1f)
            {
                throwPitch = preHeEval.EffectiveThrowPitchDeg.Value;
                if (aimX.HasValue && aimY.HasValue && aimZ.HasValue)
                {
                    float dxHe = aimX.Value - eyeX;
                    float dyHe = aimY.Value - eyeY;
                    float distHe2D = MathF.Max(1.0f, MathF.Sqrt(dxHe * dxHe + dyHe * dyHe));
                    lookZ = eyeZ - MathF.Tan(throwPitch * (MathF.PI / 180.0f)) * distHe2D;
                }
            }
            if (aimX.HasValue && aimY.HasValue && aimZ.HasValue && TryCheckContextualLaunchRayBlocked != null)
            {
                float wallPitchRad2 = Math.Clamp(throwPitch, -38.0f, 35.0f) * (MathF.PI / 180.0f);
                float yawRad2 = throwYaw * (MathF.PI / 180.0f);
                float cosP2 = MathF.Cos(wallPitchRad2);
                const float checkLen2 = 140.0f;
                bool? blockedHe = TryCheckContextualLaunchRayBlocked(
                    eyeX, eyeY, eyeZ,
                    eyeX + MathF.Cos(yawRad2) * cosP2 * checkLen2,
                    eyeY + MathF.Sin(yawRad2) * cosP2 * checkLen2,
                    eyeZ - MathF.Sin(wallPitchRad2) * checkLen2);
                if (blockedHe == true)
                {
                    _filteredInviableByReason.AddOrUpdate("CONTEXTUAL_THROW_WALL_OBSTRUCTION", 1, (_, c) => c + 1);
                    RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "WALL_OBSTRUCTION", "CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                    return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID,
                        "CONTEXTUAL_THROW_WALL_OBSTRUCTION", out rejectCategory, out rejectDetail, snap);
                }
            }
        }

        FlashSafetyEvaluation? preFlashEval = null;
        if (utilKind == "flashbang")
        {
            var teammates = GetTeammatesFlashSnapshot?.Invoke(slot, team);
            bool hasReliableOcclusion = FlashSafety.TryCheckReliableWallOcclusion != null;
            if (aimX.HasValue && aimY.HasValue && aimZ.HasValue)
            {
                if (IsContextualFlashThrowerExposedOpenLos(
                        snap.OriginX, snap.OriginY, snap.OriginZ,
                        aimX.Value, aimY.Value, aimZ.Value,
                        FlashSafety.TryCheckReliableWallOcclusion))
                {
                    _filteredInviableByReason.AddOrUpdate("FLASH_THROWER_EXPOSED_OPEN_LOS", 1, (_, c) => c + 1);
                    RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "FLASH_THROWER_EXPOSED_OPEN_LOS", "ThrowerExposedOpenLos");
                    return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER,
                        "FLASH_THROWER_EXPOSED_OPEN_LOS", out rejectCategory, out rejectDetail, snap);
                }
                bool hasNavProvider = NavDistanceProvider != null;
                float? navDistToAim = hasNavProvider
                    ? NavDistanceProvider!(snap.OriginX, snap.OriginY, snap.OriginZ, aimX.Value, aimY.Value, aimZ.Value)
                    : null;
                bool guardsOk = EvaluateContextualFlashPhysicalGuards(
                    snap.OriginX, snap.OriginY, snap.OriginZ,
                    aimX.Value, aimY.Value, aimZ.Value,
                    navDistToAim,
                    hasNavProvider,
                    hasReliableOcclusion,
                    teammates,
                    slot,
                    team,
                    out string guardReject);
                if (!guardsOk)
                {
                    _filteredInviableByReason.AddOrUpdate(guardReject, 1, (_, c) => c + 1);
                    RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", guardReject, guardReject);
                    return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER,
                        guardReject, out rejectCategory, out rejectDetail, snap);
                }
            }
            else if (!hasReliableOcclusion && teammates != null &&
                     HasAllyWithinRicochetRadius(snap.OriginX, snap.OriginY, teammates, slot, team, ContextualFlashRicochetFailSafeRadiusUnits))
            {
                _filteredInviableByReason.AddOrUpdate("FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", 1, (_, c) => c + 1);
                RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", "FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", "NoAimTargetAllyNear");
                return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER,
                    "FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", out rejectCategory, out rejectDetail, snap);
            }
            preFlashEval = FlashSafety.Evaluate(
                slot, team,
                hasValidGeometricTarget: aimX.HasValue && aimY.HasValue && aimZ.HasValue,
                snap.OriginX, snap.OriginY, snap.OriginZ,
                throwPitch, throwYaw, "STAND",
                teammates ?? Array.Empty<FlashAllyStateSnapshot>(),
                snap.VelX, snap.VelY, snap.VelZ,
                isPreValidatedLineup: false,
                callerContext: "Gate1_Contextual",
                lineupId: null);
            if (!preFlashEval.Approved)
            {
                _filteredInviableByReason.AddOrUpdate(preFlashEval.ReasonCode, 1, (_, c) => c + 1);
                RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, false, "REJECTED", preFlashEval.ReasonCode, preFlashEval.Detail);
                return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER, preFlashEval.ReasonCode, out rejectCategory, out rejectDetail, snap);
            }
        }
        if (utilKind is "flashbang" or "hegrenade")
        {
            RecordOpportunityDecision(now, team == CsTeam.CounterTerrorist ? "CT" : "TR", utilKind, "", targetSectorId, callerSource, slot, "", true, null, preFlashEval?.Approved ?? true, "APPROVED", "APPROVED", callerSource);
        }

        string reservationSectorKey = !string.IsNullOrEmpty(targetSectorId)
            ? targetSectorId
            : (aimX.HasValue && aimY.HasValue
                ? $"{utilKind}_{(int)MathF.Round(aimX.Value / 220f) * 220}_{(int)MathF.Round(aimY.Value / 220f) * 220}"
                : utilKind);
        var reservation = _lifecycleTracker.TryClaimReservation(
            slot, team, utilKind,
            reservationSectorKey,
            now, ttlSeconds: 4.5f);
        if (reservation == null)
        {
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.OTHER, "SectorReservationBusy", out rejectCategory, out rejectDetail, snap);
        }

        taskId = $"utask_{_runtime.CurrentRoundId}_{Interlocked.Increment(ref _seq)}";
        var evalEntry = new UtilityLineupEntry
        {
            LineupId = $"contextual_{utilKind}_{slot}",
            MapName = mapName,
            Side = team == CsTeam.CounterTerrorist ? "CT" : "TR",
            UtilityKind = utilKind,
            TargetSectorId = targetSectorId,
            ThrowOriginX = snap.OriginX,
            ThrowOriginY = snap.OriginY,
            ThrowOriginZ = snap.OriginZ,
            ThrowYaw = throwYaw,
            ThrowPitch = throwPitch
        };

        var trace = new UtilityTaskTraceRecord
        {
            TaskId = taskId,
            RoundId = _runtime.CurrentRoundId,
            Slot = slot,
            BotName = botName,
            Side = evalEntry.Side,
            UtilityKind = utilKind,
            WeaponDefIndex = weaponDefIndex,
            LineupId = null,
            TargetSectorId = targetSectorId,
            TargetSite = resolvedSite.ToString(),
            CallerSource = callerSource,
            IsLineupTask = false,
            StartOrigin = new[] { MathF.Round(snap.OriginX, 1), MathF.Round(snap.OriginY, 1), MathF.Round(snap.OriginZ, 1) },
            StandSpotOrigin = new[] { MathF.Round(snap.OriginX, 1), MathF.Round(snap.OriginY, 1), MathF.Round(snap.OriginZ, 1) },
            ArrivedAtStandSpot = true,
            ArrivalError2D = 0f,
            ReservationId = reservation.ReservationId,
            IntendedTargetX = aimX,
            IntendedTargetY = aimY,
            IntendedTargetZ = aimZ,
            IntendedTargetRadius = utilKind == "molotov" && callerSource == "TrPostPlantMolotovDeny" ? 165f : 280f,
            CreatedAt = now
        };

        var active = new ActiveUtilityTask
        {
            TaskId = taskId,
            ReservationId = reservation.ReservationId,
            RoundId = _runtime.CurrentRoundId,
            Slot = slot,
            BotName = botName,
            Team = team,
            WeaponDefIndex = weaponDefIndex,
            UtilityKind = utilKind,
            Lineup = null,
            SyntheticEvalEntry = evalEntry,
            TargetSectorId = targetSectorId,
            TargetSite = resolvedSite.ToString(),
            CallerSource = callerSource,
            IsLineupTask = false,
            StandX = snap.OriginX,
            StandY = snap.OriginY,
            StandZ = snap.OriginZ,
            ArrivalRadius2D = 120f,
            OriginToleranceUnits = 180f,
            ThrowPitch = throwPitch,
            ThrowYaw = throwYaw,
            ThrowType = "STAND",
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            NavigationTimeoutSeconds = 0f,
            StabilizationTimeoutSeconds = AdHocStabilizationTimeoutSeconds,
            PreNav = _runtime.CapturePreNavSnapshot(slot),
            Stage = UtilityTaskStage.DeceleratingAndStabilizing,
            StageStartedAt = now,
            CreatedAt = now,
            StartX = snap.OriginX,
            StartY = snap.OriginY,
            PreThrowFlashEval = preFlashEval,
            Trace = trace
        };

        if (!_activeBySlot.TryAdd(slot, active))
        {
            _lifecycleTracker.CancelReservation(reservation.ReservationId, "TaskSlotRace");
            return RejectTask(slot, botName, weaponDefIndex, null, callerSource, UtilityThrowRejectionReason.REPLAY_PRECONDITION, "SlotThrowAlreadyActive", out rejectCategory, out rejectDetail, snap);
        }

        Interlocked.Increment(ref _tasksAccepted);
        if (utilKind == "flashbang" && preFlashEval != null)
        {
            active.WarningSentAt ??= now;
            OnContextualFlashWarning?.Invoke(
                slot,
                team,
                preFlashEval.PredictedPop.X,
                preFlashEval.PredictedPop.Y,
                preFlashEval.PredictedPop.Z,
                preFlashEval.PredictedPop.FuseSeconds,
                now,
                taskId);
        }
        OnPendingTaskAccepted?.Invoke(new PendingUtilityAssignment(
            reservation.ReservationId,
            slot,
            team,
            utilKind,
            string.IsNullOrEmpty(targetSectorId) ? utilKind : targetSectorId,
            ReassignAttempts: 0,
            AssignedAt: now));
        OnUtilityDecisionTrace?.Invoke("DECISION", slot, team == CsTeam.CounterTerrorist ? "CT" : "TR", taskId, $"Contextual:{utilKind}", "ENQUEUED", $"{callerSource}:{targetSectorId}", now);
        OnUtilityDecisionTrace?.Invoke("INTENT", slot, team == CsTeam.CounterTerrorist ? "CT" : "TR", taskId, $"Contextual:{utilKind}", "THROW_INTENT_PUBLISHED", $"{callerSource}:{targetSectorId}", now);
        rejectCategory = default;
        rejectDetail = string.Empty;
        return true;
    }

    public void TryScheduleTeamLineupTasks(
        float now,
        bool isBombPlanted,
        ResolvedSite plantedSite,
        float roundTimeRemaining,
        float roundElapsedSinceFreezeEnd,
        TacticalPlan? ctPlan,
        TacticalPlan? trPlan,
        IReadOnlyList<CCSPlayerController> aliveBots,
        bool forceExecutePhase = false)
    {
        if (!forceExecutePhase && roundElapsedSinceFreezeEnd < 2.5f) return;
        if (!forceExecutePhase && now - _lastScheduleTime < SchedulerIntervalSeconds) return;
        _lastScheduleTime = now;

        string mapName = _mapProfileManager?.CurrentProfile?.MapName ?? "de_mirage";
        var activeEffects = _lifecycleTracker.GetActiveEffects(now);

        foreach (var entry in _catalog.Entries)
        {
            if (!string.Equals(entry.MapName, mapName, StringComparison.OrdinalIgnoreCase)) continue;
            CsTeam team = entry.Side.Equals("CT", StringComparison.OrdinalIgnoreCase)
                ? CsTeam.CounterTerrorist
                : CsTeam.Terrorist;
            string sideStr = team == CsTeam.CounterTerrorist ? "CT" : "TR";
            string normKindEarly = UtilityLifecycleTracker.NormalizeUtilityKind(entry.UtilityKind);
            string activeStrat = team == CsTeam.CounterTerrorist ? (ctPlan?.PlayId ?? "NONE") : (trPlan?.PlayId ?? "NONE");

            if (!entry.Enabled || !string.Equals(entry.DataNature, "REAL_VALIDATED", StringComparison.OrdinalIgnoreCase))
            {
                RecordOpportunityDecision(now, sideStr, normKindEarly, entry.LineupId, entry.TargetSectorId, activeStrat,
                    null, "", false, null, false, "SKIPPED", "LINEUP_UNAVAILABLE", entry.DataNature ?? "DISABLED");
                continue;
            }
            if (!_runtime.IsTeamControlled(team)) continue;

            if (_lineupCooldownUntil.TryGetValue((team, entry.LineupId), out float cdUntil) && now < cdUntil) continue;
            if (_activeBySlot.Values.Any(t => t.Team == team && string.Equals(t.Lineup?.LineupId, entry.LineupId, StringComparison.OrdinalIgnoreCase))) continue;
            if (!string.IsNullOrEmpty(entry.TargetSectorId) && _lifecycleTracker.IsSectorBlockedByOwnOrActiveUtility(entry.TargetSectorId, team, now, normKindEarly)) continue;

            ResolvedSite entrySite = MapSiteResolver.ResolveSiteCodeOnly(entry.TargetSite);
            if (!forceExecutePhase && !ShouldScheduleLineupNow(entry, team, entrySite, isBombPlanted, plantedSite, roundTimeRemaining, roundElapsedSinceFreezeEnd, ctPlan, trPlan, activeEffects, now))
            {
                string skipCat = roundTimeRemaining < 20.0f ? "TIMING_EXPIRED" : "NO_TACTICAL_OPPORTUNITY";
                string skipDet = team == CsTeam.CounterTerrorist
                    ? $"alert={ctPlan?.CurrentAlertLevel},play={ctPlan?.PlayId},elapsed={roundElapsedSinceFreezeEnd:F1}s"
                    : $"phase={trPlan?.CurrentPhase},targetSite={trPlan?.RealTargetSite},planted={isBombPlanted}";
                RecordOpportunityDecision(now, sideStr, normKindEarly, entry.LineupId, entry.TargetSectorId, activeStrat,
                    null, "", false, null, false, "SKIPPED", skipCat, skipDet);
                continue;
            }

            int weaponDef = ResolveDefIndex(entry.UtilityKind, team);
            string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(entry.UtilityKind);
            bool isRetake = team == CsTeam.CounterTerrorist && isBombPlanted && (plantedSite == entrySite || plantedSite == ResolvedSite.Unknown);
            float playDeadline = ComputeLineupPlayDeadlineSeconds(team, normKind, isRetake, isBombPlanted, roundTimeRemaining);

            // Verifica se existe substituto no mesmo bombsite antes de permitir puxar de outro setor
            var teamBots = aliveBots.Where(b => b != null && b.IsValid && b.IsBot && b.PawnIsAlive && b.Team == team).ToList();
            bool hasSameSiteSub = teamBots.Any(b =>
            {
                if (!_runtime.HasUtilityDefInInventory(b.Slot, weaponDef)) return false;
                if (_activeBySlot.ContainsKey(b.Slot) || _throwCoordinator.IsSlotActive(b.Slot)) return false;
                if (_slotObjectiveBackoffUntil.TryGetValue(b.Slot, out float sbo) && now < sbo) return false;
                if (_slotLineupBackoffUntil.TryGetValue((b.Slot, entry.LineupId), out float slbo) && now < slbo) return false;
                if (_runtime.IsSlotLockedForUtilityLineup(b.Slot, out _)) return false;
                var ctx = GetBotTacticalContext?.Invoke(b.Slot) ?? ("", false, false);
                return MapSiteResolver.ResolveSiteCodeOnly(ctx.AssignedSite) == entrySite && entrySite != ResolvedSite.Unknown;
            });

            CCSPlayerController? bestBot = null;
            float bestScore = float.MinValue;
            float bestEta = DefaultNavigationTimeoutSeconds;
            string lastRejectReason = string.Empty;
            var teamThreatsForLineup = GetKnownEnemyThreatsForTeam?.Invoke(team, 6.0f);
            bool internalCtxForLineup = isBombPlanted || isRetake || roundTimeRemaining <= 20.0f;

            foreach (var bot in teamBots)
            {
                int slot = bot.Slot;
                Interlocked.Increment(ref _candidatesEvaluated);

                if ((_slotObjectiveBackoffUntil.TryGetValue(slot, out float objUntil) && now < objUntil) ||
                    (_slotLineupBackoffUntil.TryGetValue((slot, entry.LineupId), out float slUntil) && now < slUntil))
                {
                    _filteredInviableByReason.AddOrUpdate("OBJECTIVE_LOCK_BACKOFF", 1, (_, c) => c + 1);
                    continue;
                }

                bool isAlive = _runtime.IsSlotAlive(slot, out string bName, out _, out bool enemyVisible);
                bool hasInv = _runtime.HasUtilityDefInInventory(slot, weaponDef);
                bool writerOk = _runtime.CanAuthorizeWeaponWriter(slot, "UTILITY_TASK_COORDINATOR");
                bool objLocked = _runtime.IsSlotLockedForUtilityLineup(slot, out string lockReason);
                var pos = bot.PlayerPawn.Value?.AbsOrigin;
                var vel = bot.PlayerPawn.Value?.AbsVelocity;
                if (pos == null) continue;

                bool flashApproved = true;
                string flashReason = "APPROVED_SAFE";
                if (normKind == "flashbang" && isAlive && hasInv && !enemyVisible && !objLocked && writerOk)
                {
                    var mates = GetTeammatesFlashSnapshot?.Invoke(slot, team);
                    var fEval = FlashSafety.Evaluate(
                        slot, team,
                        hasValidGeometricTarget: !string.IsNullOrWhiteSpace(entry.TargetSectorId),
                        entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ,
                        entry.ThrowPitch, entry.ThrowYaw,
                        string.IsNullOrWhiteSpace(entry.ThrowType) ? "STAND" : entry.ThrowType,
                        mates ?? Array.Empty<FlashAllyStateSnapshot>(),
                        isPreValidatedLineup: true,
                        callerContext: "Gate1_Scheduler",
                        lineupId: entry.LineupId);
                    flashApproved = fEval.Approved;
                    flashReason = fEval.ReasonCode;
                }

                var tacCtx = GetBotTacticalContext?.Invoke(slot) ?? ("", false, false);
                StandSpotSafetyResult? standSpotSafety = null;
                if (teamThreatsForLineup != null && teamThreatsForLineup.Count > 0)
                {
                    bool hasCoveringAlly = teamBots.Any(a =>
                        a.Slot != slot &&
                        a.PlayerPawn.Value?.AbsOrigin != null &&
                        MathF.Sqrt(
                            (a.PlayerPawn.Value.AbsOrigin.X - entry.ThrowOriginX) * (a.PlayerPawn.Value.AbsOrigin.X - entry.ThrowOriginX) +
                            (a.PlayerPawn.Value.AbsOrigin.Y - entry.ThrowOriginY) * (a.PlayerPawn.Value.AbsOrigin.Y - entry.ThrowOriginY)) <= 450.0f);
                    standSpotSafety = StandSpotSafetyEvaluator.Evaluate(
                        new StandSpotSafetyInput(
                            entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ,
                            pos.X, pos.Y, pos.Z,
                            normKind,
                            IsPostPlant: isBombPlanted,
                            IsRetake: isRetake,
                            IsEmergency: roundTimeRemaining <= 20.0f,
                            HasCoveringAllyNearby: hasCoveringAlly,
                            EstimatedEquipAndBrakeSeconds: 1.5f,
                            KnownThreats: teamThreatsForLineup),
                        FlashSafety.TryCheckReliableWallOcclusion);
                }
                var candCtx = new UtilityCandidateContext(
                    Slot: slot,
                    BotName: bName,
                    Team: team,
                    IsAlive: isAlive,
                    IsEnemyVisible: enemyVisible,
                    IsTeamControlled: true,
                    HasRequiredUtilityInInventory: hasInv,
                    IsC4Carrier: team == CsTeam.Terrorist && BotLocomotionDriver.HasC4(bot),
                    HasActiveUtilityTask: _activeBySlot.ContainsKey(slot) || _throwCoordinator.IsSlotActive(slot),
                    WeaponWriterAuthorized: writerOk,
                    IsObjectiveOrLeaseLocked: objLocked,
                    ObjectiveLockReason: lockReason,
                    OriginX: pos.X,
                    OriginY: pos.Y,
                    OriginZ: pos.Z,
                    VelX: vel?.X ?? 0f,
                    VelY: vel?.Y ?? 0f,
                    VelZ: vel?.Z ?? 0f,
                    AssignedSite: tacCtx.AssignedSite,
                    IsAnchorRole: tacCtx.IsAnchor,
                    IsEntryRole: tacCtx.IsEntry,
                    HasSameSiteSubstitute: hasSameSiteSub);

                var playCtx = new UtilityPlayContext(
                    UtilityKind: normKind,
                    WeaponDefIndex: weaponDef,
                    LineupId: entry.LineupId,
                    TargetSectorId: entry.TargetSectorId,
                    TargetSite: entrySite,
                    StandX: entry.ThrowOriginX,
                    StandY: entry.ThrowOriginY,
                    StandZ: entry.ThrowOriginZ,
                    PlayDeadlineSeconds: playDeadline,
                    RoundTimeRemaining: roundTimeRemaining,
                    IsRetakeOnPlantedSite: isRetake,
                    AllowCrossSitePull: false,
                    IsSectorAlreadyCovered: false,
                    IsLineupOnCooldown: false,
                    HasValidGeometricTarget: !string.IsNullOrWhiteSpace(entry.TargetSectorId),
                    FlashSafetyApproved: flashApproved,
                    FlashSafetyReason: flashReason,
                    StandSpotSafety: standSpotSafety);

                var viability = UtilityViabilityEvaluator.Evaluate(candCtx, playCtx, NavDistanceProvider);
                if (!viability.IsViable)
                {
                    lastRejectReason = viability.ReasonCode;
                    _filteredInviableByReason.AddOrUpdate(viability.ReasonCode, 1, (_, c) => c + 1);
                    string oppCat = MapViabilityReasonToOpportunityCategory(viability.ReasonCode, flashReason);
                    string roleStr = tacCtx.IsEntry ? "Entry" : (tacCtx.IsAnchor ? "Anchor" : "Support");
                    RecordOpportunityDecision(now, sideStr, normKind, entry.LineupId, entry.TargetSectorId, activeStrat,
                        slot, roleStr, hasInv, viability.EstimatedEtaSeconds, flashApproved, "REJECTED", oppCat, $"{viability.ReasonCode}:{viability.Detail}");
                    continue;
                }

                if (viability.PriorityScore > bestScore)
                {
                    bestScore = viability.PriorityScore;
                    bestBot = bot;
                    bestEta = Math.Clamp((viability.EstimatedEtaSeconds ?? DefaultNavigationTimeoutSeconds) + 3.5f, 8.0f, 19.5f);
                }
            }

            if (bestBot != null)
            {
                bool enqOk = TryEnqueueLineupTask(
                    bestBot.Slot,
                    entry,
                    forceExecutePhase ? "ExecutePhaseScheduler" : "TacticalLineupScheduler",
                    out _, out _, out string enqRejDet,
                    navigationTimeoutSeconds: bestEta,
                    isInternalContextAllowed: internalCtxForLineup);
                RecordOpportunityDecision(
                    now, sideStr, normKind, entry.LineupId, entry.TargetSectorId, activeStrat,
                    bestBot.Slot, "Selected", true, bestEta, true,
                    enqOk ? "APPROVED" : "REJECTED",
                    enqOk ? "APPROVED" : enqRejDet,
                    enqOk ? $"score={bestScore:F2}" : $"EnqueueFailed:{enqRejDet}");
            }
        }
    }

    public static float ComputeLineupPlayDeadlineSeconds(
        CsTeam team,
        string normKind,
        bool isRetake,
        bool isBombPlanted,
        float roundTimeRemaining)
    {
        if (isRetake) return 10.0f;
        if (string.Equals(normKind, "flashbang", StringComparison.OrdinalIgnoreCase)) return 9.5f;
        if (team == CsTeam.Terrorist &&
            !isBombPlanted &&
            string.Equals(normKind, "smoke", StringComparison.OrdinalIgnoreCase) &&
            roundTimeRemaining >= 35.0f)
        {
            return 14.5f;
        }
        return 10.0f;
    }

    private static bool ShouldScheduleLineupNow(
        UtilityLineupEntry entry,
        CsTeam team,
        ResolvedSite entrySite,
        bool isBombPlanted,
        ResolvedSite plantedSite,
        float roundTimeRemaining,
        float roundElapsed,
        TacticalPlan? ctPlan,
        TacticalPlan? trPlan,
        IReadOnlyList<ActiveUtilityEffect> activeEffects,
        float now)
    {
        string kind = UtilityLifecycleTracker.NormalizeUtilityKind(entry.UtilityKind);

        if (team == CsTeam.CounterTerrorist)
        {
            if (isBombPlanted)
            {
                // Retake only on planted site
                return entrySite == ResolvedSite.Unknown || plantedSite == ResolvedSite.Unknown || entrySite == plantedSite;
            }

            // Frente D: preserva utilitárias no setup passivo de retake (não joga por relógio)
            if (ctPlan != null && string.Equals(ctPlan.PlayId, "CT_RETAKE_PASSIVE_SETUP", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Smoke/molotov CT de controle inicial só dispara quando há pressão real ou abertura tardia segura
            if (kind == "smoke" && roundElapsed >= 5.0f && roundTimeRemaining >= 25.0f) return true;
            if (kind == "molotov" && roundElapsed >= 4.0f && roundTimeRemaining >= 20.0f)
            {
                if (ctPlan != null && ctPlan.CurrentAlertLevel == AlertLevel.Level0_Default)
                {
                    return false; // Preserva molotov CT até pressão legítima (Frente D / Ajuste B)
                }
                bool alreadyMolotoved = activeEffects.Any(e => e.ExpectedExpiresAt > now && e.UtilityKind == "molotov" &&
                                                               string.Equals(e.SectorId, entry.TargetSectorId, StringComparison.OrdinalIgnoreCase));
                return !alreadyMolotoved;
            }
            if (kind == "flashbang")
            {
                return ctPlan != null && ctPlan.CurrentAlertLevel >= AlertLevel.Level1_PressureNoBomb;
            }
            return false;
        }

        // TR side — Frente B: permite molotov/smoke defensivo pós-plant em rotas de retake inimigo!
        if (isBombPlanted)
        {
            if (kind is "molotov" or "smoke")
            {
                return entrySite == ResolvedSite.Unknown || plantedSite == ResolvedSite.Unknown || entrySite == plantedSite;
            }
            return false;
        }
        ResolvedSite trTargetSite = MapSiteResolver.ResolveSiteCodeOnly(trPlan?.RealTargetSite);
        if (trTargetSite != ResolvedSite.Unknown && entrySite != ResolvedSite.Unknown && trTargetSite != entrySite)
        {
            return false;
        }

        bool trExecuteOrLateStaging = trPlan == null ||
            trPlan.CurrentPhase is RoundPhase.Executing or RoundPhase.Staging ||
            roundElapsed >= 10.0f;
        if (!trExecuteOrLateStaging) return false;

        if (kind == "smoke") return true;
        if (kind == "flashbang") return trPlan != null && trPlan.CurrentPhase == RoundPhase.Executing;
        return false;
    }

    public void OnTick(float now, int gameTick, IBotControllerApi? api)
    {
        _lastApi = api;
        ProcessActiveAntiFlashTurnAways(now, gameTick);
        ProcessPendingContinuityObservations(now);
        ProcessPendingCancelWeaponObservations(gameTick);
        if (_activeBySlot.IsEmpty) return;

        foreach (var kvp in _activeBySlot.ToArray())
        {
            int slot = kvp.Key;
            var task = kvp.Value;

            if (!_runtime.IsSlotAlive(slot, out string botName, out _, out bool enemyVisible))
            {
                CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "BotInvalidOrDead", restoreNav: false, isLegitimateCancel: true, now);
                continue;
            }

            if (!_runtime.HasUtilityDefInInventory(slot, task.WeaponDefIndex) &&
                task.Stage is UtilityTaskStage.NavigatingToStandSpot or UtilityTaskStage.DeceleratingAndStabilizing)
            {
                CancelTaskInternal(task, UtilityThrowRejectionReason.INVENTORY_MISSING, "UtilityMissingBeforeThrow", restoreNav: true, isLegitimateCancel: false, now);
                continue;
            }

            bool allowRetakeApproachCriticalNav = task.CallerSource is "CtRetakeHE" or "CtRetakeFlash";
            if (_runtime.IsSlotLockedForUtilityLineup(slot, out string lockReason, allowRetakeApproachCriticalNav) &&
                task.Stage is UtilityTaskStage.NavigatingToStandSpot or UtilityTaskStage.DeceleratingAndStabilizing)
            {
                CancelTaskInternal(task, UtilityThrowRejectionReason.OBJECTIVE_LOCK, lockReason, restoreNav: true, isLegitimateCancel: true, now);
                continue;
            }

            if (enemyVisible && task.Stage is UtilityTaskStage.NavigatingToStandSpot or UtilityTaskStage.DeceleratingAndStabilizing)
            {
                _runtime.TryReadPhysicalSnapshot(slot, out var combatSnap);
                task.LastInvalidPhysSnap = combatSnap;
                CancelTaskInternal(task, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeThrow", restoreNav: true, isLegitimateCancel: true, now);
                continue;
            }

            if (task.IsLineupTask && !task.IsInternalContextAllowed &&
                task.Stage is UtilityTaskStage.NavigatingToStandSpot or UtilityTaskStage.DeceleratingAndStabilizing &&
                GetKnownEnemyThreatsForTeam != null && FlashSafety.TryCheckReliableWallOcclusion != null)
            {
                var liveThreats = GetKnownEnemyThreatsForTeam(task.Team, 4.0f);
                if (liveThreats.Count > 0 && _runtime.TryReadPhysicalSnapshot(slot, out var curSnapSafe))
                {
                    bool hasCoveringAllyLive = false;
                    var matesLive = GetTeammatesFlashSnapshot?.Invoke(slot, task.Team);
                    if (matesLive != null)
                    {
                        for (int mi = 0; mi < matesLive.Count; mi++)
                        {
                            var m = matesLive[mi];
                            if (m.Team != task.Team || m.Slot == slot || !m.StateReliable) continue;
                            float mdx = m.OriginX - task.StandX;
                            float mdy = m.OriginY - task.StandY;
                            if (mdx * mdx + mdy * mdy <= 450.0f * 450.0f)
                            {
                                hasCoveringAllyLive = true;
                                break;
                            }
                        }
                    }
                    var liveSafety = StandSpotSafetyEvaluator.Evaluate(
                        new StandSpotSafetyInput(
                            task.StandX, task.StandY, task.StandZ,
                            curSnapSafe.OriginX, curSnapSafe.OriginY, curSnapSafe.OriginZ,
                            task.UtilityKind,
                            IsPostPlant: false,
                            IsRetake: false,
                            IsEmergency: false,
                            HasCoveringAllyNearby: hasCoveringAllyLive,
                            EstimatedEquipAndBrakeSeconds: 1.5f,
                            KnownThreats: liveThreats),
                        FlashSafety.TryCheckReliableWallOcclusion);
                    if (!liveSafety.Approved)
                    {
                        _filteredInviableByReason.AddOrUpdate(liveSafety.ReasonCode, 1, (_, c) => c + 1);
                        CancelTaskInternal(task, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, liveSafety.ReasonCode, restoreNav: true, isLegitimateCancel: true, now);
                        continue;
                    }
                }
            }

            switch (task.Stage)
            {
                case UtilityTaskStage.NavigatingToStandSpot:
                {
                    if (!_runtime.TryReadPhysicalSnapshot(slot, out var snap))
                    {
                        CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "PhysicalSnapshotUnavailable", restoreNav: true, isLegitimateCancel: false, now);
                        break;
                    }

                    float dx = task.StandX - snap.OriginX;
                    float dy = task.StandY - snap.OriginY;
                    float dz = task.StandZ - snap.OriginZ;
                    float dist2D = MathF.Sqrt(dx * dx + dy * dy);
                    float dist3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    task.LastFailDist2D = dist2D;

                    if (dist2D < task.BestDist2D - 8.0f)
                    {
                        task.BestDist2D = dist2D;
                        task.LastProgressAt = now;
                    }

                    bool exactArrival = dist2D <= task.ArrivalRadius2D && MathF.Abs(dz) <= 64.0f;
                    bool stalledInsideValidatedTolerance = task.IsLineupTask &&
                        !string.Equals(task.Lineup?.LineupId, "tr_b_market_smoke_from_apps", StringComparison.OrdinalIgnoreCase) &&
                        dist3D <= (task.OriginToleranceUnits * 0.65f) &&
                        MathF.Abs(dz) <= 64.0f &&
                        (now - task.LastProgressAt) >= 1.4f;

                    if (exactArrival || stalledInsideValidatedTolerance)
                    {
                        float wdx = snap.OriginX - task.StartX;
                        float wdy = snap.OriginY - task.StartY;
                        task.Trace.WalkedDistance2D = MathF.Round(MathF.Sqrt(wdx * wdx + wdy * wdy), 1);
                        task.Trace.ArrivedAtStandSpot = true;
                        task.Trace.ArrivalError2D = MathF.Round(dist2D, 1);
                        Interlocked.Increment(ref _standSpotArrivals);

                        task.Stage = UtilityTaskStage.DeceleratingAndStabilizing;
                        task.StageStartedAt = now;
                        _runtime.PublishHoldStopBrake(slot, botName, gameTick, now, snap.OriginX, snap.OriginY, snap.OriginZ, task.LookX, task.LookY, task.LookZ);
                        break;
                    }

                    if ((now - task.StageStartedAt) >= task.NavigationTimeoutSeconds)
                    {
                        CancelTaskInternal(task, UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN, $"NavigationTimeout(dist2D={dist2D:F0}u)", restoreNav: true, isLegitimateCancel: false, now);
                        break;
                    }

                    bool forceRepathOnStall = false;
                    if ((now - task.LastProgressAt) >= 1.8f && dist2D > task.ArrivalRadius2D && task.StallRepathCount < 2)
                    {
                        task.StallRepathCount++;
                        task.LastProgressAt = now;
                        forceRepathOnStall = true;
                    }

                    float speed2D = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
                    if (task.CallerSource == "IntegratedProductionTest" &&
                        ((now - task.StageStartedAt) < 0.05f || ((int)((now - task.StageStartedAt) * 10) % 20 == 0 && (now - task.LastDiagLogAt) >= 1.8f)))
                    {
                        task.LastDiagLogAt = now;
                        Console.WriteLine($"[UtilNavDiag] slot={slot} line={task.Lineup?.LineupId} pos=({snap.OriginX:F0},{snap.OriginY:F0},{snap.OriginZ:F0}) stand=({task.StandX:F0},{task.StandY:F0},{task.StandZ:F0}) dist2D={dist2D:F0} spd={speed2D:F0} lastWinner={task.LastBlockReason}");
                    }
                    _runtime.PublishStandSpotNavigation(slot, task.StandX, task.StandY, task.StandZ, task.LookX, task.LookY, task.LookZ, hurry: true, forceRepath: forceRepathOnStall);
                    break;
                }

                case UtilityTaskStage.DeceleratingAndStabilizing:
                {
                    if (!_runtime.TryReadPhysicalSnapshot(slot, out var snap))
                    {
                        CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "PhysicalSnapshotUnavailable", restoreNav: true, isLegitimateCancel: false, now);
                        break;
                    }

                    task.LastInvalidPhysSnap = snap;
                    float dx = task.StandX - snap.OriginX;
                    float dy = task.StandY - snap.OriginY;
                    float dz = task.StandZ - snap.OriginZ;
                    float dist2D = MathF.Sqrt(dx * dx + dy * dy);
                    float dist3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    task.LastFailDist2D = dist2D;

                    // Publica freio controlado via MovementArbitrator sem relaxar qualquer critério físico
                    _runtime.PublishHoldStopBrake(slot, botName, gameTick, now, snap.OriginX, snap.OriginY, snap.OriginZ, task.LookX, task.LookY, task.LookZ);

                    bool physOk = SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(snap, task.ThrowType, out string physReject);
                    float curSpeed2D = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
                    if (physOk && task.IsLineupTask && curSpeed2D > 6.5f)
                    {
                        physOk = false;
                        physReject = $"PawnMovingPrecisionSettle(speed2D={curSpeed2D:F1})";
                    }
                    bool originOk = !task.IsLineupTask || dist3D <= task.OriginToleranceUnits;
                    if (task.UtilityKind == "flashbang" &&
                        !task.IsLineupTask &&
                        FlashSafety.TryCheckReliableWallOcclusion == null)
                    {
                        var curMates = GetTeammatesFlashSnapshot?.Invoke(slot, task.Team);
                        float aimPtX = task.Trace.IntendedTargetX ?? task.LookX;
                        float aimPtY = task.Trace.IntendedTargetY ?? task.LookY;
                        if (curMates != null &&
                            HasAllyInRicochetDangerZone(snap.OriginX, snap.OriginY, aimPtX, aimPtY, curMates, slot, task.Team))
                        {
                            _filteredInviableByReason.AddOrUpdate("FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", 1, (_, c) => c + 1);
                            CancelTaskInternal(task, UtilityThrowRejectionReason.OTHER, "FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", restoreNav: true, isLegitimateCancel: true, now);
                            break;
                        }
                    }
                    int botApiDef = -1;
                    if (api != null)
                    {
                        try { botApiDef = api.BotActiveWeaponDef(slot); } catch { botApiDef = -1; }
                    }
                    task.LastBotApiWeaponDef = botApiDef;
                    bool apiWeaponOk = api == null ? false : botApiDef >= 0;

                    if (physOk && originOk && apiWeaponOk)
                    {
                        // TAC-03 / utask_19_97: recalcula ângulos contextuais a partir do origin estabilizado (elimina drift de corrida)
                        if (!task.IsLineupTask &&
                            task.Trace.IntendedTargetX.HasValue &&
                            task.Trace.IntendedTargetY.HasValue &&
                            task.Trace.IntendedTargetZ.HasValue)
                        {
                            float tAimX = task.Trace.IntendedTargetX.Value;
                            float tAimY = task.Trace.IntendedTargetY.Value;
                            float tAimZ = task.Trace.IntendedTargetZ.Value;
                            if (task.UtilityKind == "molotov")
                            {
                                // UTL-01: preserva o solver balístico de arco baixo e validação parabólica de 6 segmentos
                                // no instante do arremesso estabilizado (nunca sobrescreve com ComputeContextualParabolicAngles).
                                float stabEyeZ = snap.OriginZ + 64.0f;
                                if (!TrySolveContextualFireBallisticAngles(
                                        snap.OriginX, snap.OriginY, snap.OriginZ,
                                        tAimX, tAimY, tAimZ,
                                        out float mYaw, out float mPitch, out float mLx, out float mLy, out float mLz, out float mFlightT))
                                {
                                    _filteredInviableByReason.AddOrUpdate("OUT_OF_BALLISTIC_RANGE", 1, (_, c) => c + 1);
                                    CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "OUT_OF_BALLISTIC_RANGE", restoreNav: true, isLegitimateCancel: true, now);
                                    break;
                                }
                                bool mClear = TryCheckContextualLaunchRayBlocked == null ||
                                    IsContextualParabolicArcClear(snap.OriginX, snap.OriginY, stabEyeZ, mYaw, mPitch, mFlightT, TryCheckContextualLaunchRayBlocked, segments: 6);
                                if (!mClear && TryCheckContextualLaunchRayBlocked != null)
                                {
                                    float[] deltaPitches = { 6.0f, -6.0f };
                                    foreach (float dp in deltaPitches)
                                    {
                                        float altPitch = Math.Clamp(mPitch + dp, ContextualFireMinPitchDeg, ContextualFireMaxPitchDeg);
                                        if (MathF.Abs(altPitch - mPitch) <= 0.5f) continue;
                                        if (!TryPredictBallisticLanding2D(snap.OriginX, snap.OriginY, stabEyeZ, mYaw, altPitch, tAimZ,
                                                out float altLx, out float altLy, out float altFt))
                                            continue;
                                        float errAlt = MathF.Sqrt((altLx - tAimX) * (altLx - tAimX) + (altLy - tAimY) * (altLy - tAimY));
                                        if (errAlt <= 260.0f &&
                                            IsContextualParabolicArcClear(snap.OriginX, snap.OriginY, stabEyeZ, mYaw, altPitch, altFt, TryCheckContextualLaunchRayBlocked, segments: 6))
                                        {
                                            mClear = true;
                                            mPitch = altPitch;
                                            float dxM = tAimX - snap.OriginX;
                                            float dyM = tAimY - snap.OriginY;
                                            float distM2D = MathF.Max(1.0f, MathF.Sqrt(dxM * dxM + dyM * dyM));
                                            mLz = stabEyeZ - MathF.Tan(mPitch * (MathF.PI / 180.0f)) * distM2D;
                                            break;
                                        }
                                    }
                                }
                                if (!mClear)
                                {
                                    _filteredInviableByReason.AddOrUpdate("CONTEXTUAL_THROW_WALL_OBSTRUCTION", 1, (_, c) => c + 1);
                                    CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "CONTEXTUAL_THROW_WALL_OBSTRUCTION", restoreNav: true, isLegitimateCancel: true, now);
                                    break;
                                }
                                task.ThrowYaw = mYaw;
                                task.ThrowPitch = mPitch;
                                task.LookX = mLx;
                                task.LookY = mLy;
                                task.LookZ = mLz;
                            }
                            else
                            {
                                ComputeContextualParabolicAngles(
                                    snap.OriginX, snap.OriginY, snap.OriginZ,
                                    tAimX, tAimY, tAimZ,
                                    out float newYaw, out float newPitch, out float newLx, out float newLy, out float newLz);
                                task.ThrowYaw = newYaw;
                                task.ThrowPitch = newPitch;
                                task.LookX = newLx;
                                task.LookY = newLy;
                                task.LookZ = newLz;

                                if (TryCheckContextualLaunchRayBlocked != null)
                                {
                                    float rePitchRad = Math.Clamp(task.ThrowPitch, -16.0f, 35.0f) * (MathF.PI / 180.0f);
                                    float reYawRad = task.ThrowYaw * (MathF.PI / 180.0f);
                                    float reCosP = MathF.Cos(rePitchRad);
                                    float reEyeZ = snap.OriginZ + 64.0f;
                                    const float reCheckLen = 140.0f;
                                    bool? reBlocked = TryCheckContextualLaunchRayBlocked(
                                        snap.OriginX, snap.OriginY, reEyeZ,
                                        snap.OriginX + MathF.Cos(reYawRad) * reCosP * reCheckLen,
                                        snap.OriginY + MathF.Sin(reYawRad) * reCosP * reCheckLen,
                                        reEyeZ - MathF.Sin(rePitchRad) * reCheckLen);
                                    if (reBlocked == true)
                                    {
                                        _filteredInviableByReason.AddOrUpdate("CONTEXTUAL_THROW_WALL_OBSTRUCTION", 1, (_, c) => c + 1);
                                        CancelTaskInternal(task, UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, "CONTEXTUAL_THROW_WALL_OBSTRUCTION", restoreNav: true, isLegitimateCancel: true, now);
                                        break;
                                    }
                                }
                            }

                            if (task.UtilityKind == "flashbang" &&
                                IsContextualFlashThrowerExposedOpenLos(
                                    snap.OriginX, snap.OriginY, snap.OriginZ,
                                    tAimX, tAimY, tAimZ,
                                    FlashSafety.TryCheckReliableWallOcclusion))
                            {
                                _filteredInviableByReason.AddOrUpdate("FLASH_THROWER_EXPOSED_OPEN_LOS", 1, (_, c) => c + 1);
                                CancelTaskInternal(task, UtilityThrowRejectionReason.OTHER, "FLASH_THROWER_EXPOSED_OPEN_LOS", restoreNav: true, isLegitimateCancel: true, now);
                                break;
                            }
                        }

                        // Gate 2 preventivo de Flash Safety: reavalia aliados imediatamente antes do Replay
                        if (task.UtilityKind == "flashbang")
                        {
                            var teammates = GetTeammatesFlashSnapshot?.Invoke(slot, task.Team);
                            bool hasTarget = HasValidGeometricTargetForFlashGate(
                                task.IsLineupTask,
                                task.TargetSectorId,
                                task.Trace.IntendedTargetX,
                                task.Trace.IntendedTargetY,
                                task.Trace.IntendedTargetZ);
                            var gate2Flash = FlashSafety.Evaluate(
                                slot, task.Team,
                                hasValidGeometricTarget: hasTarget,
                                snap.OriginX, snap.OriginY, snap.OriginZ,
                                task.ThrowPitch, task.ThrowYaw, task.ThrowType,
                                teammates ?? Array.Empty<FlashAllyStateSnapshot>(),
                                snap.VelX, snap.VelY, snap.VelZ,
                                isPreValidatedLineup: task.IsLineupTask,
                                callerContext: "Gate2_PreReplay",
                                lineupId: task.Lineup?.LineupId);
                            task.PreThrowFlashEval = gate2Flash;
                            if (!gate2Flash.Approved)
                            {
                                FlashSafety.CreateAuditRecord(
                                    task.TaskId, task.Lineup?.LineupId, task.CallerSource, slot, task.Team,
                                    snap.OriginX, snap.OriginY, snap.OriginZ, task.ThrowYaw, task.ThrowPitch, task.ThrowType,
                                    now, gate2Flash);
                                _filteredInviableByReason.AddOrUpdate(gate2Flash.ReasonCode, 1, (_, c) => c + 1);
                                CancelTaskInternal(task, UtilityThrowRejectionReason.OTHER, gate2Flash.ReasonCode, restoreNav: true, isLegitimateCancel: true, now);
                                break;
                            }
                        }

                        _runtime.CancelActiveUsercmdMovement(slot, api);
                        float spd = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
                        task.Trace.StabilizedReady = true;
                        task.Trace.PreSpeed2D = MathF.Round(spd, 2);
                        task.Trace.PreOnGround = (snap.EntityFlags & 1u) != 0u;
                        task.Trace.PreMoveType = snap.MoveType;
                        Interlocked.Increment(ref _stabilizedReadyCount);

                        bool started = _throwCoordinator.TryStartThrow(
                            slot,
                            task.WeaponDefIndex,
                            task.ThrowPitch,
                            task.ThrowYaw,
                            task.ThrowType,
                            task.ReservationId,
                            task.Lineup?.LineupId,
                            allowCalibrationOriginOverride: false,
                            overrideOrigin: null,
                            out string failReason,
                            callerSource: task.CallerSource,
                            distToStandSpot2D: task.IsLineupTask ? dist2D : null);

                        if (started)
                        {
                            task.Trace.ReplayStarted = true;
                            task.Stage = UtilityTaskStage.ExecutingReplay;
                            task.StageStartedAt = now;
                            Interlocked.Increment(ref _throwsStarted);
                            OnUtilityDecisionTrace?.Invoke("INTENT", slot, task.Team == CsTeam.CounterTerrorist ? "CT" : "TR", task.TaskId, $"Replay:{task.UtilityKind}", "REPLAY_INTENT_STARTED", task.Lineup?.LineupId ?? task.CallerSource, now);
                        }
                        else
                        {
                            var cat = DeterministicUtilityThrowCoordinator.ClassifyRejection(failReason);
                            CancelTaskInternal(task, cat, failReason, restoreNav: true, isLegitimateCancel: cat == UtilityThrowRejectionReason.COMBAT_INTERRUPTION, now);
                        }
                        break;
                    }

                    string pendingReason = !originOk
                        ? $"OutsideLineupOrigin(dist3D={dist3D:F0}u/{task.OriginToleranceUnits:F0}u)"
                        : !physOk
                            ? $"PhysicalIneligible:{physReject}"
                            : $"WeaponCacheUnprimed(BotActiveWeaponDef={botApiDef})";
                    task.LastBlockReason = pendingReason;

                    // Frente A: se estabilizou ligeiramente fora da tolerância do StandSpot (ex.: 144u/140u),
                    // permite até MaxStandSpotReApproachAttempts re-aproximações curtas sem relaxar OriginToleranceUnits!
                    if (!originOk &&
                        physOk &&
                        curSpeed2D <= Tuning.SettleSpeedThresholdUnitsPerSec &&
                        task.ReApproachCount < Tuning.MaxStandSpotReApproachAttempts &&
                        dist3D <= (task.OriginToleranceUnits + Tuning.MaxReApproachExtraDistanceUnits) &&
                        (now - task.CreatedAt) < (task.NavigationTimeoutSeconds - 1.5f))
                    {
                        task.ReApproachCount++;
                        task.Stage = UtilityTaskStage.NavigatingToStandSpot;
                        task.StageStartedAt = now;
                        _runtime.PublishStandSpotNavigation(slot, task.StandX, task.StandY, task.StandZ, task.LookX, task.LookY, task.LookZ, hurry: false);
                        break;
                    }

                    if ((now - task.StageStartedAt) >= task.StabilizationTimeoutSeconds)
                    {
                        var cat = DeterministicUtilityThrowCoordinator.ClassifyRejection(pendingReason);
                        CancelTaskInternal(task, cat, pendingReason, restoreNav: true, isLegitimateCancel: false, now);
                    }
                    break;
                }

                case UtilityTaskStage.ExecutingReplay:
                {
                    if (!_throwCoordinator.IsSlotActive(slot))
                    {
                        // Coordinator encerrou sem EventGrenadeThrown confirmar (ex.: inimigo visível / timeout / hurt)
                        var lastAttempt = _throwCoordinator.ExportAuditSnapshot().RecentAttempts
                            .LastOrDefault(a => a.ReservationId == task.ReservationId);
                        string reason = lastAttempt?.Outcome ?? "ReplayEndedWithoutThrow";
                        var cat = DeterministicUtilityThrowCoordinator.ClassifyRejection(reason);
                        bool legit = reason is "CancelledByEnemyVisible" or "CancelledByDamage" or "CancelledByDeath" or "CancelledByRoundEnd";
                        CancelTaskInternal(task, cat, reason, restoreNav: true, isLegitimateCancel: legit, now);
                    }
                    break;
                }

                case UtilityTaskStage.RestoringAndContinuing:
                {
                    bool replaying = false;
                    if (api != null)
                    {
                        try { replaying = api.IsReplaying(slot); } catch { replaying = false; }
                    }

                    bool activeNotGrenade = true;
                    if (!_runtime.TryGetActiveWeaponDef(slot, out int? activeDef) ||
                        !activeDef.HasValue ||
                        UtilityLineupCatalog.IsWeaponDefMatchUtility(activeDef, task.WeaponDefIndex))
                    {
                        activeNotGrenade = false;
                        _runtime.RestoreBestFirearm(slot);
                    }

                    if (!replaying) task.Trace.AuthorityRestored = true;
                    if (activeNotGrenade) task.Trace.WeaponRestored = true;

                    float elapsed = now - task.StageStartedAt;
                    bool hasExplicitContinuation = task.ContinuationX.HasValue && task.ContinuationY.HasValue && task.ContinuationZ.HasValue;

                    if (task.Trace.AuthorityRestored && task.Trace.WeaponRestored && !hasExplicitContinuation)
                    {
                        FinishCompletedTask(task, movedUnits: 0f, now, enqueuePassiveContinuityWindow: true);
                        break;
                    }

                    if (hasExplicitContinuation && _runtime.TryReadPhysicalSnapshot(slot, out var contSnap))
                    {
                        float mdx = contSnap.OriginX - task.StandX;
                        float mdy = contSnap.OriginY - task.StandY;
                        float moved = MathF.Sqrt(mdx * mdx + mdy * mdy);
                        task.Trace.ContinuityMovedUnits = MathF.Round(moved, 1);
                        if (task.Trace.AuthorityRestored && task.Trace.WeaponRestored && moved >= 80.0f)
                        {
                            FinishCompletedTask(task, moved, now);
                            break;
                        }
                    }

                    if (elapsed >= PostThrowContinuityWaitTimeoutSeconds)
                    {
                        FinishCompletedTask(task, task.Trace.ContinuityMovedUnits, now);
                    }
                    break;
                }
            }
        }
    }

    public void OnGrenadeThrown(int slot, string weaponName, float now)
    {
        if (!_activeBySlot.TryGetValue(slot, out var task)) return;
        if (task.Stage != UtilityTaskStage.ExecutingReplay) return;

        task.Trace.GrenadeThrownConfirmed = true;
        string throwId = $"throw_{task.RoundId}_{Interlocked.Increment(ref _throwSeq)}";
        task.Trace.ReservationId ??= task.ReservationId;
        task.Trace.ThrowId = throwId;
        if (_runtime.TryReadPhysicalSnapshot(slot, out var throwSnap))
        {
            task.Trace.ThrowerYawAtThrow = MathF.Round(throwSnap.Yaw, 1);
            task.Trace.ReleaseDeltaFromStandSpot = new[]
            {
                MathF.Round(throwSnap.OriginX - task.StandX, 2),
                MathF.Round(throwSnap.OriginY - task.StandY, 2),
                MathF.Round(throwSnap.OriginZ - task.StandZ, 2)
            };
            task.Trace.ReleaseVelocity = new[]
            {
                MathF.Round(throwSnap.VelX, 2),
                MathF.Round(throwSnap.VelY, 2),
                MathF.Round(throwSnap.VelZ, 2)
            };
            task.Trace.ReleasePitch = MathF.Round(throwSnap.Pitch, 2);
            task.Trace.ReleasePosture = (throwSnap.Ducked != 0 || throwSnap.DuckAmount > 0.5f) ? "CROUCH" : task.ThrowType;
            var mates = GetTeammatesFlashSnapshot?.Invoke(slot, task.Team);
            if (mates != null && mates.Count > 0)
            {
                float minMate = mates
                    .Where(m => m.Slot != slot)
                    .Select(m => MathF.Sqrt((m.OriginX - throwSnap.OriginX) * (m.OriginX - throwSnap.OriginX) + (m.OriginY - throwSnap.OriginY) * (m.OriginY - throwSnap.OriginY)))
                    .DefaultIfEmpty(float.PositiveInfinity)
                    .Min();
                if (float.IsFinite(minMate)) task.Trace.NearestAllyDistAtRelease = MathF.Round(minMate, 1);
            }
        }
        Interlocked.Increment(ref _throwsConfirmed);
        OnPendingTaskReleased?.Invoke(slot);
        OnTaskThrowConfirmed?.Invoke(task.TaskId, task.ReservationId, slot, throwId, now);
        OnUtilityDecisionTrace?.Invoke("PHYSICAL_ACTION", slot, task.Team == CsTeam.CounterTerrorist ? "CT" : "TR", task.TaskId, $"Throw:{task.UtilityKind}", "THROWN_CONFIRMED", weaponName ?? "", now);

        FlashSafetyAuditRecord? flashAudit = null;
        FlashContextualTacticalRecord? flashTac = null;
        if (task.UtilityKind == "flashbang" && task.PreThrowFlashEval != null)
        {
            flashAudit = FlashSafety.CreateAuditRecord(
                task.TaskId, task.Lineup?.LineupId, task.CallerSource, slot, task.Team,
                task.StandX, task.StandY, task.StandZ, task.ThrowYaw, task.ThrowPitch, task.ThrowType,
                now, task.PreThrowFlashEval);
            task.FlashAuditRecord = flashAudit;
            var etSlots = GetExecuteEntryTraderSlots?.Invoke(task.Team) ?? (null, null);
            flashTac = new FlashContextualTacticalRecord
            {
                TaskId = task.TaskId,
                RoundId = task.RoundId,
                Side = task.Team == CsTeam.CounterTerrorist ? "CT" : "TR",
                CallerSource = task.CallerSource,
                ThrowerSlot = slot,
                EntrySlot = etSlots.EntrySlot,
                TraderSlot = etSlots.TraderSlot,
                IntendedSectorId = task.TargetSectorId,
                WarningSentAt = MathF.Round(task.WarningSentAt ?? now, 3),
                ThrownAt = now,
                PredictedPop = new[] { MathF.Round(task.PreThrowFlashEval.PredictedPop.X, 1), MathF.Round(task.PreThrowFlashEval.PredictedPop.Y, 1), MathF.Round(task.PreThrowFlashEval.PredictedPop.Z, 1) },
                SafetyGateApproved = task.PreThrowFlashEval.Approved,
                SafetyGateReason = task.PreThrowFlashEval.ReasonCode
            };
            lock (_gate)
            {
                _flashContextualRecords.Add(flashTac);
                while (_flashContextualRecords.Count > MaxFlashContextualAuditEntries) _flashContextualRecords.RemoveAt(0);
            }
        }

        OnConfirmedThrowChat?.Invoke(slot, task.Team, task.BotName, task.UtilityKind, task.TargetSectorId);
        if (task.UtilityKind == "hegrenade" && string.IsNullOrEmpty(task.Trace.HeOutcomeClassification))
        {
            task.Trace.HeOutcomeClassification = "HE_THROWN";
        }

        lock (_gate)
        {
            _pendingDetonations.Add(new PendingDetonationObservation
            {
                Trace = task.Trace,
                RoundId = task.RoundId,
                ReservationId = task.ReservationId,
                ThrowId = throwId,
                Slot = slot,
                Team = task.Team,
                UtilityKind = task.UtilityKind,
                EvalEntry = task.SyntheticEvalEntry,
                IntendedTargetX = task.Trace.IntendedTargetX,
                IntendedTargetY = task.Trace.IntendedTargetY,
                IntendedTargetZ = task.Trace.IntendedTargetZ,
                IntendedTargetRadius = task.Trace.IntendedTargetRadius ?? 280f,
                StandX = task.StandX,
                StandY = task.StandY,
                StandZ = task.StandZ,
                ThrownAt = now,
                FlashAuditRecord = flashAudit,
                FlashTacticalRecord = flashTac
            });
            while (_pendingDetonations.Count > 64)
            {
                _pendingDetonations.RemoveAt(0);
            }
        }

        task.Stage = UtilityTaskStage.RestoringAndContinuing;
        task.StageStartedAt = now;
        if (task.UtilityKind == "flashbang")
        {
            float fuseSec = task.PreThrowFlashEval?.PredictedPop.FuseSeconds ?? 1.625f;
            float awayX, awayY, awayZ;
            if (task.PreThrowFlashEval != null)
            {
                float dpx = task.PreThrowFlashEval.PredictedPop.X - task.StandX;
                float dpy = task.PreThrowFlashEval.PredictedPop.Y - task.StandY;
                float dpLen = MathF.Sqrt(dpx * dpx + dpy * dpy);
                if (dpLen > 1f)
                {
                    awayX = task.StandX - (dpx / dpLen) * 400f;
                    awayY = task.StandY - (dpy / dpLen) * 400f;
                }
                else
                {
                    float awayYawRad = (task.ThrowYaw + 180.0f) * (MathF.PI / 180.0f);
                    awayX = task.StandX + MathF.Cos(awayYawRad) * 400f;
                    awayY = task.StandY + MathF.Sin(awayYawRad) * 400f;
                }
                awayZ = task.StandZ + 12.0f;
                task.WarningSentAt ??= now;
                // Renova aviso anti-flash para aliados próximos com o TaskId real para limpeza exata na detonação
                OnContextualFlashWarning?.Invoke(
                    slot,
                    task.Team,
                    task.PreThrowFlashEval.PredictedPop.X,
                    task.PreThrowFlashEval.PredictedPop.Y,
                    task.PreThrowFlashEval.PredictedPop.Z,
                    fuseSec,
                    now,
                    task.TaskId);
            }
            else
            {
                float awayYawRad = (task.ThrowYaw + 180.0f) * (MathF.PI / 180.0f);
                awayX = task.StandX + MathF.Cos(awayYawRad) * 400f;
                awayY = task.StandY + MathF.Sin(awayYawRad) * 400f;
                awayZ = task.StandZ + 12.0f;
            }
            // Frente A: Look-only overlay no MovementArbitrator vence EmergencyFallback/TacticalNavigation!
            _runtime.SetAntiFlashLookOverride(slot, awayX, awayY, awayZ, now + fuseSec + 0.25f, slot, task.TaskId);
            _runtime.PublishAntiFlashTurnAway(slot, task.BotName, _runtime.CurrentServerTick, now, task.ThrowYaw, task.StandX, task.StandY, task.StandZ);
            _activeAntiFlashTurnAways[slot] = new ActiveAntiFlashTurnAway
            {
                Slot = slot,
                BotName = task.BotName,
                ThrowYawDeg = task.ThrowYaw,
                OriginX = task.StandX,
                OriginY = task.StandY,
                OriginZ = task.StandZ,
                StartedAt = now,
                ExpiresAt = now + fuseSec + 0.25f
            };
            Interlocked.Increment(ref _antiFlashTurnAwayCount);
            return;
        }
        _runtime.RestorePostThrowNavigation(slot, task.PreNav, task.ContinuationX, task.ContinuationY, task.ContinuationZ);
    }

    public void OnDetonationObserved(string utilityKind, int? ownerSlot, float x, float y, float z, float now, int entityId = 0)
    {
        string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        lock (_gate)
        {
            PruneOldPendingLocked(now);

            // T01: Deduplicação estrita por (kind, entityId) quando entityId > 0
            if (entityId > 0 && !_seenTaskDetonationEntities.Add((normKind, entityId)))
            {
                LastDetDiag = $"DuplicateIgnored(kind={normKind},entity={entityId})";
                return;
            }

            PendingDetonationObservation? match = null;
            if (ownerSlot.HasValue)
            {
                // T01: Se o dono é conhecido, NUNCA atribuir à tarefa de outro lançador!
                match = _pendingDetonations.FirstOrDefault(p =>
                    p.DetonatedAt < 0f &&
                    p.Slot == ownerSlot.Value &&
                    string.Equals(p.UtilityKind, normKind, StringComparison.OrdinalIgnoreCase) &&
                    (now - p.ThrownAt) <= 9.0f);

                if (match == null)
                {
                    Interlocked.Increment(ref _unattributedDetonationsCount);
                    if (_unattributedDetonations.Count < 128)
                    {
                        _unattributedDetonations.Add(new UnattributedDetonationRecord(
                            MathF.Round(now, 3), _runtime.CurrentRoundId, normKind, entityId, ownerSlot,
                            MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1), "OwnerMismatchOrNoPendingTaskForOwner"));
                    }
                    LastDetDiag = $"UNATTRIBUTED(kind={normKind},owner={ownerSlot},entity={entityId},reason=OwnerMismatchOrNoPending)";
                    return;
                }
            }
            else
            {
                // T01: Sem dono conhecido (ex.: EventInfernoStartburn), exige candidato ÚNICO compatível em round, tipo, tempo e alcance físico
                var candidates = _pendingDetonations.Where(p =>
                    p.DetonatedAt < 0f &&
                    p.RoundId == _runtime.CurrentRoundId &&
                    string.Equals(p.UtilityKind, normKind, StringComparison.OrdinalIgnoreCase) &&
                    (now - p.ThrownAt) <= 7.5f &&
                    MathF.Sqrt((x - p.StandX) * (x - p.StandX) + (y - p.StandY) * (y - p.StandY)) <= 1450.0f)
                    .ToList();

                if (candidates.Count == 1)
                {
                    match = candidates[0];
                }
                else
                {
                    string reason = candidates.Count == 0 ? "NoUnownedCandidateInRange" : $"AmbiguousMultipleCandidates({candidates.Count})";
                    Interlocked.Increment(ref _unattributedDetonationsCount);
                    if (_unattributedDetonations.Count < 128)
                    {
                        _unattributedDetonations.Add(new UnattributedDetonationRecord(
                            MathF.Round(now, 3), _runtime.CurrentRoundId, normKind, entityId, null,
                            MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1), reason));
                    }
                    LastDetDiag = $"UNATTRIBUTED(kind={normKind},owner=null,entity={entityId},reason={reason})";
                    return;
                }
            }

            LastDetDiag = $"Matched(task={match.Trace.TaskId},slot={match.Slot},kind={normKind},entity={entityId},now={now:F2})";

            match.MatchedEntityId = entityId > 0 ? entityId : null;
            match.DetonatedAt = now;
            match.DetX = x;
            match.DetY = y;
            match.DetZ = z;
            if (entityId > 0) match.Trace.ProjectileEntityId = entityId;
            match.Trace.DetonationConfirmed = true;
            match.Trace.LandingPosition = new[] { MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1) };
            OnTaskDetonationLinked?.Invoke(
                match.Trace.TaskId,
                match.ReservationId ?? string.Empty,
                match.ThrowId ?? string.Empty,
                match.Slot,
                entityId,
                x,
                y,
                z,
                now);
            Interlocked.Increment(ref _detonationsConfirmed);

            float tdx = x - match.StandX;
            float tdy = y - match.StandY;
            float distThrower2D = MathF.Sqrt(tdx * tdx + tdy * tdy);
            match.DetDistThrower2D = distThrower2D;

            // T01: Resolve referência REAL de alvo. NUNCA usa (x,y,z) da explosão como próprio alvo para zerar erro!
            LineupTargetReference? targetRef = null;
            if (match.EvalEntry != null && !match.EvalEntry.LineupId.StartsWith("contextual_", StringComparison.Ordinal))
            {
                targetRef = UtilityLineupTacticalEvaluator.ResolveTarget(match.EvalEntry, _mapProfileManager);
            }
            else if (match.IntendedTargetX.HasValue && match.IntendedTargetY.HasValue && match.IntendedTargetZ.HasValue)
            {
                float ix = match.IntendedTargetX.Value;
                float iy = match.IntendedTargetY.Value;
                float iz = match.IntendedTargetZ.Value;
                targetRef = new LineupTargetReference("intended_contextual", ix, iy, iz, match.IntendedTargetRadius,
                    ix - 120f, iy, iz + 64f, ix + 120f, iy, iz + 64f);
            }

            if (normKind == "flashbang")
            {
                // Ler diagnóstico anti-flash ANTES de limpar o override da task!
                if (_runtime.TryGetAntiFlashDiag(match.Slot, out var afDiag) &&
                    (string.IsNullOrEmpty(afDiag.TaskId) || string.Equals(afDiag.TaskId, match.Trace.TaskId, StringComparison.Ordinal)))
                {
                    match.Trace.AntiFlashPreempted = afDiag.Preempted;
                    match.Trace.AntiFlashWinningWriter = afDiag.WinningWriter;
                    match.Trace.AntiFlashInterruptReason = afDiag.InterruptReason;
                    match.Trace.AntiFlashStepsApplied = afDiag.StepsApplied;
                }
                _activeAntiFlashTurnAways.TryRemove(match.Slot, out _);
                _runtime.ClearAntiFlashLookByTask(match.Trace.TaskId);
                if (_runtime.TryReadPhysicalSnapshot(match.Slot, out var detSnap))
                {
                    match.Trace.ThrowerYawAtDetonation = MathF.Round(detSnap.Yaw, 1);
                    float refYaw = match.Trace.ThrowerYawAtThrow ?? match.EvalEntry?.ThrowYaw ?? detSnap.Yaw;
                    float delta = MathF.Abs(SyntheticGrenadeReplayBuilder.NormalizeYawDegrees(detSnap.Yaw - refYaw));
                    match.Trace.AntiFlashYawDeltaDeg = MathF.Round(delta, 1);
                    match.Trace.AntiFlashTurnObserved = delta >= 60.0f;
                }
                if (match.FlashAuditRecord != null)
                {
                    FlashSafety.RecordObservedDetonation(match.FlashAuditRecord, x, y, z, now);
                }
                if (match.FlashTacticalRecord != null)
                {
                    match.FlashTacticalRecord.DetonatedAt = now;
                    match.FlashTacticalRecord.ObservedPop = new[] { MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1) };
                    match.FlashTacticalRecord.AntiFlashYawDeltaDeg = match.Trace.AntiFlashYawDeltaDeg;
                    match.FlashTacticalRecord.AntiFlashTurnObserved = match.Trace.AntiFlashTurnObserved;
                    match.FlashTacticalRecord.TacticalClassification = ClassifyFlashTacticalOutcome(match.FlashTacticalRecord);
                }
            }

            if (targetRef == null)
            {
                // Sem referência de alvo esperada: marca explicitamente EFFECT_UNKNOWN (jamais erro 0!)
                match.Trace.LandingError2D = null;
                match.Trace.TacticalEffectVerified = false;
                match.Trace.TacticalEffectStatus = "EFFECT_UNKNOWN";
                match.Trace.TacticalEffectDetail = "NoExpectedTargetReference(EFFECT_UNKNOWN)";
                return;
            }

            float dx = x - targetRef.TargetX;
            float dy = y - targetRef.TargetY;
            float dz = z - targetRef.TargetZ;
            float err2D = MathF.Sqrt(dx * dx + dy * dy);
            match.DetTargetRef = targetRef;
            match.DetErr2D = err2D;
            match.DetDz = dz;
            match.Trace.LandingError2D = MathF.Round(err2D, 1);

            // T03: Classificação pós-plant molotov explícita (FireCoverageVerified vs PhysicalMiss)
            if (normKind == "molotov" && string.Equals(match.Trace.CallerSource, "TrPostPlantMolotovDeny", StringComparison.Ordinal))
            {
                bool fireCoversC4 = err2D <= Math.Max(165f, targetRef.MaxRadius2D) && MathF.Abs(dz) <= 90f;
                bool wasVer = match.Trace.TacticalEffectVerified;
                match.Trace.TacticalEffectVerified = fireCoversC4;
                match.Trace.TacticalEffectStatus = fireCoversC4 ? "FIRE_COVERAGE_VERIFIED" : "PHYSICAL_MISS";
                match.Trace.TacticalEffectDetail = $"postPlantC4Dist2D={err2D:F1}u/rad={targetRef.MaxRadius2D:F0}u,dz={dz:F0}u";
                if (!wasVer && fireCoversC4) Interlocked.Increment(ref _tacticalEffectsVerified);
                else if (wasVer && !fireCoversC4) Interlocked.Decrement(ref _tacticalEffectsVerified);
                return;
            }

            var eval = UtilityLineupTacticalEvaluator.EvaluateTacticalEffect(
                normKind, x, y, z, err2D, dz, distThrower2D, targetRef,
                match.Trace.AlliesBlindedCount, match.Trace.MaxAllyBlindDuration);
            bool wasVerified = match.Trace.TacticalEffectVerified;
            match.Trace.TacticalEffectVerified = eval.Verified;
            match.Trace.TacticalEffectStatus = eval.Verified ? "VERIFIED" : "PHYSICAL_MISS";
            match.Trace.TacticalEffectDetail = eval.Detail;
            if (normKind == "hegrenade")
            {
                if (match.Trace.HeDamageObserved > 0)
                {
                    match.Trace.HeOutcomeClassification = "HE_DAMAGE_VERIFIED";
                }
                else
                {
                    match.Trace.HeOutcomeClassification = eval.Verified ? "HE_NO_DAMAGE_BUT_USEFUL" : "HE_DETONATED";
                }
            }
            if (!wasVerified && eval.Verified) Interlocked.Increment(ref _tacticalEffectsVerified);
            else if (wasVerified && !eval.Verified) Interlocked.Decrement(ref _tacticalEffectsVerified);
        }
    }

    public void RecordHeDamageObserved(int attackerSlot, int damage, float now)
    {
        if (damage <= 0) return;
        lock (_gate)
        {
            PruneOldPendingLocked(now);
            var match = _pendingDetonations.LastOrDefault(p =>
                p.UtilityKind == "hegrenade" &&
                p.Slot == attackerSlot &&
                (now - p.ThrownAt) <= 6.5f);
            if (match == null)
            {
                return;
            }
            match.Trace.HeDamageObserved += damage;
            match.Trace.HeOutcomeClassification = "HE_DAMAGE_VERIFIED";
            match.Trace.TacticalEffectVerified = true;
            match.Trace.TacticalEffectStatus = "HE_DAMAGE_VERIFIED";
            match.Trace.TacticalEffectDetail = $"heDamage={match.Trace.HeDamageObserved}";
        }
    }

    public void OnPlayerBlind(CCSPlayerController? victim, CCSPlayerController? attacker, float blindDuration, float now)
    {
        if (victim == null || !victim.IsValid) return;
        lock (_gate)
        {
            PruneOldPendingLocked(now);
            PendingDetonationObservation? match = null;
            if (attacker != null && attacker.IsValid)
            {
                match = _pendingDetonations.LastOrDefault(p =>
                    p.UtilityKind == "flashbang" &&
                    p.Slot == attacker.Slot &&
                    (now - p.ThrownAt) <= 5.0f);
            }
            match ??= _pendingDetonations.LastOrDefault(p =>
                p.UtilityKind == "flashbang" &&
                p.DetonatedAt > 0f &&
                (now - p.DetonatedAt) <= 0.35f);

            if (match == null) return;
            if (victim.Team != match.Team)
            {
                if (match.FlashAuditRecord != null)
                {
                    FlashSafety.RecordObservedEnemyBlind(match.FlashAuditRecord, victim.Slot, blindDuration);
                }
                if (match.FlashTacticalRecord != null)
                {
                    float rounded = MathF.Round(blindDuration, 2);
                    if (!match.FlashTacticalRecord.EnemyBlindDurationsBySlot.ContainsKey(victim.Slot))
                        match.FlashTacticalRecord.EnemiesBlindedCount++;
                    match.FlashTacticalRecord.EnemyBlindDurationsBySlot[victim.Slot] = rounded;
                    if (rounded > match.FlashTacticalRecord.MaxEnemyBlindDuration)
                        match.FlashTacticalRecord.MaxEnemyBlindDuration = rounded;
                    match.FlashTacticalRecord.BlindDurationsBySlot[victim.Slot] = rounded;
                    match.FlashTacticalRecord.TacticalClassification = ClassifyFlashTacticalOutcome(match.FlashTacticalRecord);
                }
                return;
            }

            match.Trace.AlliesBlindedCount++;
            if (blindDuration > match.Trace.MaxAllyBlindDuration)
            {
                match.Trace.MaxAllyBlindDuration = MathF.Round(blindDuration, 2);
            }

            if (match.FlashTacticalRecord != null)
            {
                float rounded = MathF.Round(blindDuration, 2);
                match.FlashTacticalRecord.AlliesBlindedCount++;
                match.FlashTacticalRecord.AllyBlindDurationsBySlot[victim.Slot] = rounded;
                if (rounded > match.FlashTacticalRecord.MaxAllyBlindDuration)
                    match.FlashTacticalRecord.MaxAllyBlindDuration = rounded;
                match.FlashTacticalRecord.BlindDurationsBySlot[victim.Slot] = rounded;
                if (match.FlashTacticalRecord.EntrySlot == victim.Slot && blindDuration > match.FlashTacticalRecord.EntryBlindDuration)
                {
                    match.FlashTacticalRecord.EntryBlindDuration = MathF.Round(blindDuration, 2);
                    match.FlashTacticalRecord.EntryRecoverySeconds = MathF.Round(blindDuration, 2);
                }
                match.FlashTacticalRecord.TacticalClassification = ClassifyFlashTacticalOutcome(match.FlashTacticalRecord);
            }

            if (match.FlashAuditRecord != null)
            {
                FlashSafety.RecordObservedAllyBlind(match.FlashAuditRecord, victim.Slot, blindDuration);
            }

            if (match.DetTargetRef != null)
            {
                var eval = UtilityLineupTacticalEvaluator.EvaluateTacticalEffect(
                    "flashbang", match.DetX, match.DetY, match.DetZ, match.DetErr2D, match.DetDz, match.DetDistThrower2D,
                    match.DetTargetRef, match.Trace.AlliesBlindedCount, match.Trace.MaxAllyBlindDuration);
                bool wasVerified = match.Trace.TacticalEffectVerified;
                match.Trace.TacticalEffectVerified = eval.Verified;
                match.Trace.TacticalEffectDetail = eval.Detail;
                if (wasVerified && !eval.Verified) Interlocked.Decrement(ref _tacticalEffectsVerified);
            }
        }
    }

    public bool CancelTaskForSlot(int slot, UtilityThrowRejectionReason reasonCategory, string reasonDetail, bool restoreNav = true, bool isLegitimateCancel = true)
    {
        if (!_activeBySlot.TryGetValue(slot, out var task)) return false;
        CancelTaskInternal(task, reasonCategory, reasonDetail, restoreNav, isLegitimateCancel, _runtime.CurrentServerTime);
        return true;
    }

    public ContextualHeEvaluation EvaluateContextualHe(
        int slot,
        CsTeam team,
        string botName,
        string callerSource,
        float originX,
        float originY,
        float originZ,
        float? aimX,
        float? aimY,
        float? aimZ,
        string targetSectorId,
        float throwPitchDeg,
        float throwYawDeg,
        IReadOnlyList<FlashAllyStateSnapshot>? teammates,
        float informationConfidence = 0.60f,
        float objectiveUrgency = 0.25f,
        float combatExposureRisk = 0.15f)
    {
        Interlocked.Increment(ref _heContextualEvaluationsTotal);
        string targetArea = !string.IsNullOrWhiteSpace(targetSectorId)
            ? targetSectorId
            : (aimX.HasValue && aimY.HasValue ? $"({aimX.Value:F0},{aimY.Value:F0})" : "NONE");

        if (!aimX.HasValue || !aimY.HasValue || !aimZ.HasValue)
        {
            return RecordHeEval(new ContextualHeEvaluation(0f, 0f, targetArea, 0f, 0f, combatExposureRisk, objectiveUrgency, 0.8f, false, "HE_NO_TARGET", "Sem setor ou alvo geométrico válido."));
        }

        if (teammates == null)
        {
            return RecordHeEval(new ContextualHeEvaluation(0.4f, informationConfidence, targetArea, 1.0f, 1.0f, combatExposureRisk, objectiveUrgency, 0.8f, false, "HE_SAFETY_UNPROVEN_PRESERVED", "Snapshot de aliados indisponível (fail-safe)."));
        }

        float dx = aimX.Value - originX;
        float dy = aimY.Value - originY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float detTime = Math.Clamp(dist2D / 600.0f, 0.75f, 1.65f);

        // Trajetória parabólica aproximada da HE + verificação em 3 segmentos via RayTrace real
        float startZ = originZ + 64.0f;
        float pitchRad = throwPitchDeg * (MathF.PI / 180.0f);
        float yawRad = throwYawDeg * (MathF.PI / 180.0f);
        float speed = 650.0f;
        float gravity = 320.0f;
        float cosP = MathF.Cos(pitchRad);
        float vx = MathF.Cos(yawRad) * cosP * speed;
        float vy = MathF.Sin(yawRad) * cosP * speed;
        float vz = -MathF.Sin(pitchRad) * speed + 90.0f;

        bool flightClear = true;
        float effectiveThrowPitch = throwPitchDeg;
        bool hasRay = FlashSafety.TryCheckReliableWallOcclusion != null;
        if (hasRay)
        {
            float t1 = detTime * 0.333f;
            float t2 = detTime * 0.667f;
            float p1x = originX + vx * t1, p1y = originY + vy * t1, p1z = startZ + vz * t1 - 0.5f * gravity * t1 * t1;
            float p2x = originX + vx * t2, p2y = originY + vy * t2, p2z = startZ + vz * t2 - 0.5f * gravity * t2 * t2;
            float p3x = aimX.Value, p3y = aimY.Value, p3z = aimZ.Value + 20.0f;

            bool? s1 = FlashSafety.TryCheckReliableWallOcclusion!(originX, originY, startZ, p1x, p1y, p1z);
            if (s1 == true)
            {
                // TAC-03: se o arco alto bateu em teto baixo no primeiro terço, testa 1 arco raso antes de bloquear
                float flatPitch = MathF.Max(throwPitchDeg, -14.0f);
                if (flatPitch > throwPitchDeg + 1.5f)
                {
                    float fPitchRad = flatPitch * (MathF.PI / 180.0f);
                    float fCosP = MathF.Cos(fPitchRad);
                    float fVx = MathF.Cos(yawRad) * fCosP * speed;
                    float fVy = MathF.Sin(yawRad) * fCosP * speed;
                    float fVz = -MathF.Sin(fPitchRad) * speed + 90.0f;
                    float fp1x = originX + fVx * t1, fp1y = originY + fVy * t1, fp1z = startZ + fVz * t1 - 0.5f * gravity * t1 * t1;
                    bool? fs1 = FlashSafety.TryCheckReliableWallOcclusion!(originX, originY, startZ, fp1x, fp1y, fp1z);
                    if (fs1 == false)
                    {
                        effectiveThrowPitch = flatPitch;
                        s1 = false;
                        vx = fVx; vy = fVy; vz = fVz;
                        p1x = fp1x; p1y = fp1y; p1z = fp1z;
                        p2x = originX + fVx * t2; p2y = originY + fVy * t2; p2z = startZ + fVz * t2 - 0.5f * gravity * t2 * t2;
                    }
                }
            }
            if (s1 == true)
            {
                return RecordHeEval(new ContextualHeEvaluation(0.3f, informationConfidence, targetArea, detTime, 1.0f, combatExposureRisk, objectiveUrgency, 0.85f, false, "HE_EARLY_WALL_BOUNCE_RISK", "Parede/teto no primeiro terço do voo da HE (risco de ricochete)."));
            }
            bool? s2 = s1 == false ? FlashSafety.TryCheckReliableWallOcclusion!(p1x, p1y, p1z, p2x, p2y, p2z) : s1;
            bool? s3 = s2 == false ? FlashSafety.TryCheckReliableWallOcclusion!(p2x, p2y, p2z, p3x, p3y, p3z) : s2;
            flightClear = s1 == false && s2 == false && s3 == false;
            if (s2 == true || s3 == true)
            {
                // Em obstrução intermediária, só preserva se algum aliado estiver próximo ao ponto provável de ricochete
                float bx = s2 == true ? p2x : p3x;
                float by = s2 == true ? p2y : p3y;
                if (teammates.Any(a => a.Team == team && MathF.Sqrt((a.OriginX - bx) * (a.OriginX - bx) + (a.OriginY - by) * (a.OriginY - by)) <= 360.0f))
                {
                    return RecordHeEval(new ContextualHeEvaluation(0.3f, informationConfidence, targetArea, detTime, 0.9f, combatExposureRisk, objectiveUrgency, 0.8f, false, "HE_TRAJECTORY_OBSTRUCTED_PRESERVED", "Obstrução intermediária com aliado próximo ao possível ricochete."));
                }
            }
        }

        float maxAllyRisk = 0f;
        float leadT = Math.Clamp(detTime * 0.65f, 0f, 1.0f);
        foreach (var ally in teammates)
        {
            if (ally.Team != team) continue;
            if (!ally.StateReliable)
            {
                return RecordHeEval(new ContextualHeEvaluation(0.4f, informationConfidence, targetArea, detTime, 1.0f, combatExposureRisk, objectiveUrgency, 0.85f, false, "HE_SAFETY_UNPROVEN_PRESERVED", $"Estado do aliado slot {ally.Slot} não confiável."));
            }

            float fx = ally.OriginX + ally.VelX * leadT;
            float fy = ally.OriginY + ally.VelY * leadT;
            float fz = ally.OriginZ + (ally.IsDucked ? 46f : 64f);

            float dNow = MathF.Sqrt((ally.OriginX - aimX.Value) * (ally.OriginX - aimX.Value) + (ally.OriginY - aimY.Value) * (ally.OriginY - aimY.Value));
            float dFut = MathF.Sqrt((fx - aimX.Value) * (fx - aimX.Value) + (fy - aimY.Value) * (fy - aimY.Value));
            float minD = MathF.Min(dNow, dFut);

            float allySpd = MathF.Sqrt(ally.VelX * ally.VelX + ally.VelY * ally.VelY);
            float towardDot = 0f;
            if (allySpd >= 70.0f && dNow > 1e-3f)
            {
                towardDot = (ally.VelX * (aimX.Value - ally.OriginX) + ally.VelY * (aimY.Value - ally.OriginY)) / (allySpd * dNow);
            }

            float effectiveDangerRadius = (towardDot > 0.35f && allySpd >= 70.0f) ? 420.0f : 360.0f;
            bool closeToThrower = ally.Slot != slot && MathF.Sqrt((ally.OriginX - originX) * (ally.OriginX - originX) + (ally.OriginY - originY) * (ally.OriginY - originY)) <= 140.0f;
            if (closeToThrower)
            {
                return RecordHeEval(new ContextualHeEvaluation(0.35f, informationConfidence, targetArea, detTime, 0.95f, combatExposureRisk, objectiveUrgency, 0.85f, false, "HE_ALLY_SPLASH_RISK", $"Aliado slot {ally.Slot} muito próximo ao lançador (<=140u)."));
            }

            if (minD <= effectiveDangerRadius)
            {
                bool occluded = flightClear && hasRay &&
                    FlashSafety.TryCheckReliableWallOcclusion!(fx, fy, fz, aimX.Value, aimY.Value, aimZ.Value + 20f) == true;
                if (!occluded)
                {
                    maxAllyRisk = MathF.Max(maxAllyRisk, Math.Clamp(1.0f - minD / 450.0f, 0.45f, 1.0f));
                    return RecordHeEval(new ContextualHeEvaluation(0.35f, informationConfidence, targetArea, detTime, maxAllyRisk, combatExposureRisk, objectiveUrgency, 0.85f, false, "HE_ALLY_SPLASH_RISK", $"Aliado slot {ally.Slot} exposto à explosão (minD={minD:F0}u, rad={effectiveDangerRadius:F0}u)."));
                }
            }
        }

        float expectedVal = callerSource switch
        {
            "ContextualLowHpFinisherHE" => 0.85f,
            "CtRetakeHE" => 0.72f,
            "CtAudioContainHE" => 0.68f,
            "TrExecuteHE" => 0.68f,
            _ => 0.62f
        } * Math.Clamp(informationConfidence, 0.25f, 1.0f);

        float preservationVal = 0.25f + combatExposureRisk * 0.40f + objectiveUrgency * 0.35f;
        if (expectedVal < preservationVal)
        {
            return RecordHeEval(new ContextualHeEvaluation(expectedVal, informationConfidence, targetArea, detTime, maxAllyRisk, combatExposureRisk, objectiveUrgency, preservationVal, false, "HE_PRESERVED_LOW_VALUE", $"Valor tático ({expectedVal:F2}) < preservação ({preservationVal:F2})."));
        }

        return RecordHeEval(new ContextualHeEvaluation(expectedVal, informationConfidence, targetArea, detTime, maxAllyRisk, combatExposureRisk, objectiveUrgency, preservationVal, true, "APPROVED_HE_CONTEXTUAL", $"HE segura e justificada ({callerSource}, conf={informationConfidence:F2}).", EffectiveThrowPitchDeg: effectiveThrowPitch));
    }

    private ContextualHeEvaluation RecordHeEval(ContextualHeEvaluation eval)
    {
        var enriched = eval.RoundId == 0
            ? eval with { RoundId = _runtime.CurrentRoundId, Timestamp = MathF.Round(_runtime.CurrentServerTime, 3) }
            : eval;
        if (enriched.Approved) Interlocked.Increment(ref _heContextualApprovedTotal);
        else
        {
            Interlocked.Increment(ref _heContextualBlockedTotal);
            _heContextualBlocksByReason.AddOrUpdate(enriched.ReasonCode, 1, (_, c) => c + 1);
        }
        lock (_gate)
        {
            _heContextualEvaluations.Add(enriched);
            while (_heContextualEvaluations.Count > MaxHeContextualAuditEntries) _heContextualEvaluations.RemoveAt(0);
        }
        return enriched;
    }

    public static string ClassifyFlashTacticalOutcome(FlashContextualTacticalRecord rec)
    {
        if (!rec.SafetyGateApproved) return "UNSAFE_FLASH";
        if (!rec.DetonatedAt.HasValue) return "INSUFFICIENT_EVIDENCE";
        if (rec.EntryBlindDuration >= 0.75f) return "ALLY_BLIND_COMPROMISED_ENTRY";
        if (rec.MaxAllyBlindDuration >= 0.75f) return "UNCOORDINATED_FLASH";
        if (rec.EnemiesBlindedCount > 0 && rec.AlliesBlindedCount == 0) return "TACTICALLY_SUCCESSFUL";
        if (rec.EnemiesBlindedCount > 0 && rec.MaxAllyBlindDuration < 0.75f) return "TACTICALLY_USEFUL_WITH_MINOR_ALLY_BLIND";
        if (rec.EnemiesBlindedCount == 0 && rec.AlliesBlindedCount == 0 && !string.IsNullOrWhiteSpace(rec.IntendedSectorId))
            return "VALID_PRECAUTION_NO_ENEMY_PRESENT";
        return "NO_TACTICAL_GAIN";
    }

    public IReadOnlyList<FlashContextualTacticalRecord> GetFlashContextualRecordsSnapshot()
    {
        lock (_gate) { return _flashContextualRecords.ToList(); }
    }

    public IReadOnlyList<ContextualHeEvaluation> GetHeContextualEvaluationsSnapshot()
    {
        lock (_gate) { return _heContextualEvaluations.ToList(); }
    }

    private void ProcessActiveAntiFlashTurnAways(float now, int gameTick)
    {
        if (_activeAntiFlashTurnAways.IsEmpty) return;
        foreach (var kv in _activeAntiFlashTurnAways.ToArray())
        {
            var af = kv.Value;
            if (now >= af.ExpiresAt)
            {
                _activeAntiFlashTurnAways.TryRemove(kv.Key, out _);
                continue;
            }
            if (!_runtime.IsSlotAlive(af.Slot, out _, out _, out bool enemyVisible) || enemyVisible)
            {
                _activeAntiFlashTurnAways.TryRemove(kv.Key, out _);
                continue;
            }
            if (_runtime.TryReadPhysicalSnapshot(af.Slot, out var curSnap))
            {
                _runtime.PublishAntiFlashTurnAway(af.Slot, af.BotName, gameTick, now, af.ThrowYawDeg, curSnap.OriginX, curSnap.OriginY, curSnap.OriginZ);
            }
        }
    }

    private void ProcessPendingContinuityObservations(float now)
    {
        List<PendingContinuityObservation> snapshot;
        lock (_gate)
        {
            if (_pendingContinuity.Count == 0) return;
            snapshot = _pendingContinuity.ToList();
        }

        var finished = new List<PendingContinuityObservation>();
        foreach (var obs in snapshot)
        {
            float elapsed = now - obs.StartedAt;
            bool alive = _runtime.IsSlotAlive(obs.Slot, out _, out _, out _);
            if (alive && _runtime.TryReadPhysicalSnapshot(obs.Slot, out var snap))
            {
                float dx = snap.OriginX - obs.PostRestoreX;
                float dy = snap.OriginY - obs.PostRestoreY;
                float moved = MathF.Sqrt(dx * dx + dy * dy);
                if (moved > obs.MaxMoved2D) obs.MaxMoved2D = moved;
                float curSpd2D = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
                if (curSpd2D > obs.MaxSpeed2D) obs.MaxSpeed2D = curSpd2D;
                obs.Trace.ContinuityMovedUnits = MathF.Round(obs.MaxMoved2D, 1);
                obs.Trace.MaxPostThrowSpeed2D = MathF.Round(obs.MaxSpeed2D, 1);

                var diag = _runtime.GetPostThrowDiagnosticState(obs.Slot, now);
                obs.Trace.ActiveControllerAfterThrow = diag.ControllerName;
                obs.Trace.HasLegitimateMovementOrderAfterThrow = diag.HasMovementOrder;
                obs.Trace.LegitimateHoldObserved = diag.IsLegitimateHold;
                obs.Trace.LastAppliedWinningSource = diag.WinningSource;
                obs.Trace.LastAppliedWinningReason = diag.WinningReason;
                obs.Trace.LastAppliedIntentAgeSeconds = diag.IntentAgeSeconds.HasValue ? MathF.Round(diag.IntentAgeSeconds.Value, 3) : null;
                obs.Trace.LastAppliedOrderVersion = diag.OrderVersion;
                obs.Trace.RemainingPathDistanceAfterThrow = diag.RemainingPathDistance.HasValue ? MathF.Round(diag.RemainingPathDistance.Value, 1) : null;

                bool isFreshWinner = diag.IntentAgeSeconds.HasValue && diag.IntentAgeSeconds.Value <= 0.60f;
                if (diag.IsCombatOverride || diag.IsObjectiveLock)
                {
                    obs.SamplesWithCombatOrObjectiveOverride++;
                }
                else if (diag.IsLegitimateHold)
                {
                    obs.SamplesWithExplicitHold++;
                }
                else if (!diag.HasMovementOrder)
                {
                    obs.SamplesWithoutFreshOrder++;
                }
                else if (isFreshWinner)
                {
                    obs.SamplesWithFreshAppliedMoveOrder++;
                }
                else
                {
                    obs.SamplesOrderNotConsumed++;
                    // V01: Recuperação única e segura caso exista ordem válida mas sem vencedor fresco aplicado (nunca readquire replay nem interrompe objetivo!)
                    if (!obs.RecoveryAttempted && elapsed >= 0.75f && obs.MaxMoved2D < 15.0f && !diag.IsObjectiveLock && !diag.IsCombatOverride)
                    {
                        obs.RecoveryAttempted = true;
                        obs.Trace.PostThrowRecoveryAttempted = true;
                        _runtime.RestorePostThrowNavigation(obs.Slot, obs.PreNav, obs.ContinuationX, obs.ContinuationY, obs.ContinuationZ);
                    }
                }

                if (obs.MaxMoved2D >= PhysicalMovementConfirmedThresholdUnits)
                {
                    obs.Trace.PhysicalMovementObserved = true;
                    obs.Trace.ContinuityClassification = "MOVEMENT_OBSERVED";
                    obs.Trace.ContinuityStatus = "MOVEMENT_OBSERVED";
                    Interlocked.Increment(ref _physicalMovementObservedCount);
                    _continuityClassCounts.AddOrUpdate("MOVEMENT_OBSERVED", 1, (_, c) => c + 1);
                    finished.Add(obs);
                    continue;
                }
            }

            if (!alive || elapsed >= PostThrowContinuityWaitTimeoutSeconds)
            {
                string cls;
                if (!alive && elapsed < 0.50f && obs.MaxMoved2D < 20.0f)
                {
                    cls = "INSUFFICIENT_EVIDENCE";
                }
                else if (obs.MaxMoved2D >= PhysicalMovementConfirmedThresholdUnits)
                {
                    cls = "MOVEMENT_OBSERVED";
                    obs.Trace.PhysicalMovementObserved = true;
                    Interlocked.Increment(ref _physicalMovementObservedCount);
                }
                else if (obs.SamplesWithCombatOrObjectiveOverride > 0 && obs.SamplesWithCombatOrObjectiveOverride >= obs.SamplesWithFreshAppliedMoveOrder)
                {
                    if (obs.Trace.ControlResumed)
                    {
                        cls = "LEGITIMATE_HOLD";
                        obs.Trace.LegitimateHoldObserved = true;
                    }
                    else
                    {
                        cls = "AUTHORITY_CONFLICT";
                    }
                }
                else if (obs.SamplesWithExplicitHold > 0 && obs.SamplesWithExplicitHold >= obs.SamplesWithFreshAppliedMoveOrder)
                {
                    cls = "LEGITIMATE_HOLD";
                }
                else if (obs.SamplesWithoutFreshOrder > 0 && obs.SamplesWithFreshAppliedMoveOrder == 0 && obs.SamplesOrderNotConsumed == 0)
                {
                    cls = "NO_VALID_ORDER";
                }
                else if (obs.SamplesOrderNotConsumed > obs.SamplesWithFreshAppliedMoveOrder)
                {
                    cls = "ORDER_NOT_CONSUMED";
                }
                else if (obs.SamplesWithFreshAppliedMoveOrder > 0 && obs.MaxMoved2D < 20.0f)
                {
                    cls = "GEOMETRY_BLOCK";
                }
                else if (obs.MaxMoved2D < 20.0f)
                {
                    cls = "MOVEMENT_UNEXPECTED";
                }
                else
                {
                    cls = "CONTROL_RESTORED";
                }

                obs.Trace.ContinuityClassification = cls;
                obs.Trace.ContinuityStatus = cls;
                _continuityClassCounts.AddOrUpdate(cls, 1, (_, c) => c + 1);
                finished.Add(obs);
            }
        }

        if (finished.Count > 0)
        {
            lock (_gate)
            {
                foreach (var f in finished) _pendingContinuity.Remove(f);
            }
        }
    }

    private void FinishCompletedTask(ActiveUtilityTask task, float movedUnits, float now, bool enqueuePassiveContinuityWindow = false)
    {
        if (!_activeBySlot.TryRemove(task.Slot, out _)) return;
        task.Stage = UtilityTaskStage.Completed;
        task.Trace.ContinuityMovedUnits = MathF.Round(movedUnits, 1);
        bool controlOk = task.Trace.AuthorityRestored && task.Trace.WeaponRestored;
        bool movedOk = movedUnits >= PhysicalMovementConfirmedThresholdUnits;
        task.Trace.ControlResumed = controlOk;
        task.Trace.PhysicalMovementObserved = movedOk;
        task.Trace.ContinuityResumed = controlOk;
        task.Trace.FinalStage = UtilityTaskStage.Completed.ToString();
        task.Trace.FinishedAt = now;
        OnUtilityDecisionTrace?.Invoke("RESULT", task.Slot, task.Team == CsTeam.CounterTerrorist ? "CT" : "TR", task.TaskId, $"Complete:{task.UtilityKind}", "COMPLETED", $"moved={movedUnits:F1}u,ctrl={controlOk}", now);
        if (controlOk)
        {
            Interlocked.Increment(ref _continuityResumedCount);
            Interlocked.Increment(ref _controlResumedCount);
        }

        if (controlOk && enqueuePassiveContinuityWindow && !movedOk)
        {
            var (ctrl, hasMoveOrder, isLegitHold) = _runtime.GetPostThrowControllerState(task.Slot);
            task.Trace.ActiveControllerAfterThrow = ctrl;
            task.Trace.HasLegitimateMovementOrderAfterThrow = hasMoveOrder;
            task.Trace.LegitimateHoldObserved = isLegitHold;
            task.Trace.ContinuityClassification = "CONTROL_RESTORED";
            task.Trace.ContinuityStatus = "OBSERVING_POST_RESTORE_MOVEMENT";
            float startX = task.StandX;
            float startY = task.StandY;
            if (_runtime.TryReadPhysicalSnapshot(task.Slot, out var postSnap))
            {
                startX = postSnap.OriginX;
                startY = postSnap.OriginY;
            }
            lock (_gate)
            {
                _pendingContinuity.Add(new PendingContinuityObservation
                {
                    Trace = task.Trace,
                    Slot = task.Slot,
                    PreNav = task.PreNav,
                    ContinuationX = task.ContinuationX,
                    ContinuationY = task.ContinuationY,
                    ContinuationZ = task.ContinuationZ,
                    PostRestoreX = startX,
                    PostRestoreY = startY,
                    StartedAt = now
                });
                _completedTraces.Add(task.Trace);
                while (_completedTraces.Count > 256) _completedTraces.RemoveAt(0);
            }
            return;
        }

        string finalCls = controlOk
            ? (movedOk ? "MOVEMENT_OBSERVED" : "CONTROL_RESTORED")
            : "INSUFFICIENT_OBSERVATION";
        task.Trace.ContinuityClassification = finalCls;
        task.Trace.ContinuityStatus = controlOk
            ? (movedOk ? "CONTROL_RESUMED_WITH_MOVEMENT" : "CONTROL_RESUMED_NO_MOVEMENT_OBSERVED")
            : "CONTROL_INCOMPLETE";
        _continuityClassCounts.AddOrUpdate(finalCls, 1, (_, c) => c + 1);
        if (movedOk)
        {
            Interlocked.Increment(ref _physicalMovementObservedCount);
        }
        lock (_gate)
        {
            _completedTraces.Add(task.Trace);
            while (_completedTraces.Count > 256) _completedTraces.RemoveAt(0);
        }
    }

    private static void SetCancelContinuityStatusIfEligible(UtilityTaskTraceRecord trace, string status)
    {
        if (trace.ContinuityStatus == "PENDING" || trace.ContinuityStatus.StartsWith("CANCELLED_", StringComparison.Ordinal))
        {
            trace.ContinuityStatus = status;
        }
    }

    private void ProcessPendingCancelWeaponObservations(int gameTick)
    {
        List<PendingCancelWeaponObservation>? snapshotList;
        lock (_gate)
        {
            if (_pendingCancelWeaponObs.Count == 0) return;
            snapshotList = new List<PendingCancelWeaponObservation>(_pendingCancelWeaponObs);
        }

        List<PendingCancelWeaponObservation>? toRemove = null;
        for (int i = 0; i < snapshotList.Count; i++)
        {
            var obs = snapshotList[i];
            int elapsed = Math.Max(0, gameTick - obs.StartTick);
            obs.Audit.ObservationTicksElapsed = elapsed;

            if (!_runtime.IsSlotAlive(obs.Slot, out _, out _, out _))
            {
                obs.Audit.DeployDelayClassification = "BOT_DEAD";
                obs.Audit.FinalStatus = "CANCELLED_BOT_DEAD";
                SetCancelContinuityStatusIfEligible(obs.Trace, "CANCELLED_BOT_DEAD");
                (toRemove ??= new List<PendingCancelWeaponObservation>()).Add(obs);
                continue;
            }

            bool freshRead = _runtime.TryReadWeaponEquipSnapshot(obs.Slot, out var snap, isCombatEmergency: obs.Audit.CancelReasonCategory == UtilityThrowRejectionReason.COMBAT_INTERRUPTION.ToString());
            if (freshRead)
            {
                obs.Audit.PostCancelActiveWeapon = snap.ActiveWeaponName;
                obs.Audit.PostCancelActiveWeaponDef = snap.ActiveWeaponDef;
                obs.Audit.PostCancelWeaponDeployReady = snap.DeployReady;
                obs.Audit.PostCancelIsFirearm = snap.IsFirearm;
                obs.Audit.NextPrimaryAttackTickAtEnd = snap.NextPrimaryAttackTick;
                obs.Audit.PostCancelAttackTickDelta = snap.NextPrimaryAttackTick - gameTick;

                if (snap.IsFirearm)
                {
                    if (!obs.Audit.TicksToFirearmEquipped.HasValue)
                        obs.Audit.TicksToFirearmEquipped = elapsed;

                    if (snap.DeployReady)
                    {
                        if (!obs.Audit.TicksToFirearmReady.HasValue)
                            obs.Audit.TicksToFirearmReady = elapsed;
                        if (!obs.Audit.FirstFireOpportunityTick.HasValue)
                            obs.Audit.FirstFireOpportunityTick = gameTick;
                        obs.Trace.WeaponRestored = true;
                        obs.Audit.DeployDelayClassification = "READY_CONFIRMED";
                        obs.Audit.FinalStatus = "CANCELLED_FIREARM_CONFIRMED";
                        SetCancelContinuityStatusIfEligible(obs.Trace, "CANCELLED_FIREARM_CONFIRMED");
                        (toRemove ??= new List<PendingCancelWeaponObservation>()).Add(obs);
                        continue;
                    }
                    else if (obs.Audit.FinalStatus == "OBSERVING")
                    {
                        obs.Audit.FinalStatus = "OBSERVING_EQUIPPED_DEPLOYING";
                    }
                }
            }

            if (elapsed >= PreThrowCancelWeaponObserveMaxTicks)
            {
                if (obs.Audit.FinalStatus == "OBSERVING_EQUIPPED_DEPLOYING" && freshRead && snap.IsFirearm)
                {
                    int deltaEnd = snap.NextPrimaryAttackTick - gameTick;
                    obs.Audit.DeployDelayClassification = (deltaEnd > 0 && deltaEnd <= 192)
                        ? "ENGINE_DRAW_OR_RELOAD_PENDING"
                        : "REAL_WEAPON_DEPLOY_BLOCK";
                    obs.Audit.FinalStatus = "CANCELLED_EQUIPPED_NOT_DEPLOYED";
                    SetCancelContinuityStatusIfEligible(obs.Trace, "CANCELLED_EQUIPPED_NOT_DEPLOYED");
                }
                else if (obs.Audit.FinalStatus == "OBSERVING_EQUIPPED_DEPLOYING")
                {
                    obs.Audit.DeployDelayClassification = "EXPIRED_WITHOUT_FRESH_FIREARM";
                    obs.Audit.FinalStatus = "CANCELLED_NO_FIREARM_CONFIRMED";
                    SetCancelContinuityStatusIfEligible(obs.Trace, "CANCELLED_NO_FIREARM_CONFIRMED");
                }
                else if (obs.Audit.FinalStatus == "OBSERVING")
                {
                    obs.Audit.DeployDelayClassification = "NO_FIREARM_CONFIRMED";
                    obs.Audit.FinalStatus = "CANCELLED_NO_FIREARM_CONFIRMED";
                    SetCancelContinuityStatusIfEligible(obs.Trace, "CANCELLED_NO_FIREARM_CONFIRMED");
                }
                (toRemove ??= new List<PendingCancelWeaponObservation>()).Add(obs);
            }
        }

        if (toRemove != null)
        {
            lock (_gate)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    _pendingCancelWeaponObs.Remove(toRemove[i]);
            }
        }
    }

    private void CancelTaskInternal(
        ActiveUtilityTask task,
        UtilityThrowRejectionReason reasonCategory,
        string reasonDetail,
        bool restoreNav,
        bool isLegitimateCancel,
        float now)
    {
        if (!_activeBySlot.TryRemove(task.Slot, out _)) return;

        int cancelTick = _runtime.CurrentServerTick;
        var cancelStage = task.Stage;
        bool isCombatCancel = reasonCategory == UtilityThrowRejectionReason.COMBAT_INTERRUPTION;
        bool hadPreSnap = _runtime.TryReadWeaponEquipSnapshot(task.Slot, out var preCancelWepSnap, isCombatEmergency: isCombatCancel);
        string requestedWepAtCancel = "NONE";

        _runtime.CancelActiveUsercmdMovement(task.Slot, _lastApi);
        bool coordinatorActive = _throwCoordinator.IsSlotActive(task.Slot);
        if (coordinatorActive)
        {
            requestedWepAtCancel = "COORDINATOR_RESTORE_BEST_FIREARM";
            _throwCoordinator.CancelThrowForSlot(task.Slot, reasonDetail, restoreWeapon: true);
        }
        else
        {
            if (task.Stage != UtilityTaskStage.RestoringAndContinuing)
            {
                _lifecycleTracker.CancelReservation(task.ReservationId, reasonDetail);
            }
            if (reasonCategory == UtilityThrowRejectionReason.COMBAT_INTERRUPTION &&
                !_runtime.IsSlotObjectiveOrLeaseLocked(task.Slot, out _) &&
                (!_runtime.TryGetActiveWeaponDef(task.Slot, out int? curDef) ||
                 !curDef.HasValue ||
                 UtilityLineupCatalog.IsWeaponDefMatchUtility(curDef, task.WeaponDefIndex) ||
                 curDef.Value == 42 || curDef.Value == 59))
            {
                requestedWepAtCancel = "BEST_FIREARM";
                _runtime.RestoreBestFirearm(task.Slot);
            }
        }

        if (!task.Trace.GrenadeThrownConfirmed)
        {
            bool isRoundEndReset = string.Equals(reasonDetail, "RoundEndReset", StringComparison.OrdinalIgnoreCase);
            var wepAudit = new PreThrowCancelWeaponAuditRecord
            {
                CancelTick = cancelTick,
                CancelServerTime = MathF.Round(now, 3),
                CancelFromStage = cancelStage.ToString(),
                CancelReasonCategory = reasonCategory.ToString(),
                CancelReasonDetail = reasonDetail,
                ActiveWeaponAtCancel = hadPreSnap ? preCancelWepSnap.ActiveWeaponName : string.Empty,
                ActiveWeaponDefAtCancel = hadPreSnap ? preCancelWepSnap.ActiveWeaponDef : null,
                RequestedWeaponAtCancel = requestedWepAtCancel,
                WeaponAuthorityAuthorized = hadPreSnap && preCancelWepSnap.AuthorityCanWrite,
                WeaponAuthorityReason = hadPreSnap ? preCancelWepSnap.AuthorityReason : "SNAPSHOT_UNAVAILABLE",
                WeaponDeployReadyAtCancel = hadPreSnap && preCancelWepSnap.DeployReady,
                IsFirearmAtCancel = hadPreSnap && preCancelWepSnap.IsFirearm,
                NextPrimaryAttackTickAtCancel = hadPreSnap ? preCancelWepSnap.NextPrimaryAttackTick : 0,
                PostCancelActiveWeapon = isRoundEndReset && hadPreSnap ? preCancelWepSnap.ActiveWeaponName : string.Empty,
                PostCancelActiveWeaponDef = isRoundEndReset && hadPreSnap ? preCancelWepSnap.ActiveWeaponDef : null,
                PostCancelIsFirearm = isRoundEndReset && hadPreSnap && preCancelWepSnap.IsFirearm,
                PostCancelWeaponDeployReady = isRoundEndReset && hadPreSnap && preCancelWepSnap.DeployReady,
                DeployDelayClassification = isRoundEndReset ? "ROUND_END_RESET" : string.Empty,
                FinalStatus = isRoundEndReset ? "CANCELLED_ROUND_END_RESET" : "OBSERVING",
            };
            task.Trace.PreThrowCancelWeaponAudit = wepAudit;
            if (isRoundEndReset)
            {
                SetCancelContinuityStatusIfEligible(task.Trace, "CANCELLED_ROUND_END_RESET");
            }
            else
            {
                lock (_gate)
                {
                    while (_pendingCancelWeaponObs.Count >= MaxPendingCancelWeaponObservations)
                        _pendingCancelWeaponObs.RemoveAt(0);
                    _pendingCancelWeaponObs.Add(new PendingCancelWeaponObservation
                    {
                        Trace = task.Trace,
                        Audit = wepAudit,
                        Slot = task.Slot,
                        StartTick = cancelTick,
                    });
                }
            }
        }

        if (!task.Trace.ReplayStarted && !coordinatorActive)
        {
            // Escopo 1.1: evita loop de re-enqueue em objetivos críticos (ex.: 18x BombObjective:Defusing).
            // Aplica backoff por slot em OBJECTIVE_LOCK e só libera o cooldown do time se o lançador morreu.
            if (reasonCategory == UtilityThrowRejectionReason.OBJECTIVE_LOCK)
            {
                _slotObjectiveBackoffUntil[task.Slot] = now + ObjectiveLockSlotBackoffSeconds;
                if (task.Lineup != null)
                {
                    _slotLineupBackoffUntil[(task.Slot, task.Lineup.LineupId)] = now + ObjectiveLockSlotLineupBackoffSeconds;
                }
            }
            else if (reasonCategory == UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN && task.Lineup != null)
            {
                _slotLineupBackoffUntil[(task.Slot, task.Lineup.LineupId)] = now + OutsideOriginSlotLineupBackoffSeconds;
            }
            else if (task.Lineup != null && !task.Trace.GrenadeThrownConfirmed &&
                     reasonDetail is "BotInvalidOrDead" or "ThrowerDied" or "EnemyVisibleBeforeThrow" or "PlayerHurtDuringThrow")
            {
                _lineupCooldownUntil.TryRemove((task.Team, task.Lineup.LineupId), out _);
            }
            _throwCoordinator.RecordExternalRejection(
                task.Slot,
                task.BotName,
                task.WeaponDefIndex,
                task.Lineup?.LineupId,
                task.ReservationId,
                reasonCategory,
                reasonDetail,
                task.CallerSource,
                task.LastInvalidPhysSnap,
                task.LastFailDist2D,
                task.LastBotApiWeaponDef);
            _rejectionsByReason.AddOrUpdate(reasonCategory, 1, (_, c) => c + 1);
        }

        if (isLegitimateCancel) Interlocked.Increment(ref _legitimateCancellations);

        if (task.UtilityKind == "flashbang")
        {
            _runtime.ClearAntiFlashLookByTask(task.TaskId);
        }
        if (restoreNav)
        {
            _runtime.RestorePostThrowNavigation(task.Slot, task.PreNav, null, null, null);
        }

        task.Stage = UtilityTaskStage.Cancelled;
        task.Trace.FinalStage = UtilityTaskStage.Cancelled.ToString();
        task.Trace.CancelOrRejectCategory = reasonCategory.ToString();
        task.Trace.CancelOrRejectDetail = reasonDetail;
        task.Trace.FinishedAt = now;
        OnUtilityDecisionTrace?.Invoke("RESULT", task.Slot, task.Team == CsTeam.CounterTerrorist ? "CT" : "TR", task.TaskId, $"Cancel:{task.UtilityKind}", "CANCELLED", $"{reasonCategory}:{reasonDetail}", now);
        if (task.UtilityKind == "flashbang" && task.PreThrowFlashEval != null)
        {
            lock (_gate)
            {
                var existing = _flashContextualRecords.FirstOrDefault(r => r.TaskId == task.TaskId);
                if (existing != null)
                {
                    existing.CancelOrRejectReason = $"{reasonCategory}:{reasonDetail}";
                }
                else
                {
                    _flashContextualRecords.Add(new FlashContextualTacticalRecord
                    {
                        TaskId = task.TaskId,
                        RoundId = task.RoundId,
                        Side = task.Team == CsTeam.CounterTerrorist ? "CT" : "TR",
                        CallerSource = task.CallerSource,
                        ThrowerSlot = task.Slot,
                        IntendedSectorId = task.TargetSectorId,
                        SafetyGateApproved = task.PreThrowFlashEval.Approved,
                        SafetyGateReason = task.PreThrowFlashEval.ReasonCode,
                        CancelOrRejectReason = $"{reasonCategory}:{reasonDetail}",
                        PredictedPop = new[] { MathF.Round(task.PreThrowFlashEval.PredictedPop.X, 1), MathF.Round(task.PreThrowFlashEval.PredictedPop.Y, 1), MathF.Round(task.PreThrowFlashEval.PredictedPop.Z, 1) },
                        TacticalClassification = task.PreThrowFlashEval.Approved ? "INSUFFICIENT_EVIDENCE" : "UNSAFE_FLASH"
                    });
                    while (_flashContextualRecords.Count > MaxFlashContextualAuditEntries) _flashContextualRecords.RemoveAt(0);
                }
            }
        }
        OnTaskCancelled?.Invoke(task.TaskId, task.ReservationId, task.Slot, task.UtilityKind, reasonCategory, reasonDetail, now);

        lock (_gate)
        {
            _completedTraces.Add(task.Trace);
            while (_completedTraces.Count > 256) _completedTraces.RemoveAt(0);
        }
    }

    private bool RejectTask(
        int slot,
        string botName,
        int weaponDefIndex,
        string? lineupId,
        string callerSource,
        UtilityThrowRejectionReason reasonCategory,
        string rawDetail,
        out UtilityThrowRejectionReason outCategory,
        out string outDetail,
        PawnPhysicalSnapshot? snap = null,
        float? dist2D = null)
    {
        outCategory = reasonCategory;
        outDetail = rawDetail;
        _rejectionsByReason.AddOrUpdate(reasonCategory, 1, (_, c) => c + 1);
        _throwCoordinator.RecordExternalRejection(
            slot, botName, weaponDefIndex, lineupId, string.Empty,
            reasonCategory, rawDetail, callerSource, snap, dist2D);
        return false;
    }

    private void PruneOldPendingLocked(float now)
    {
        _pendingDetonations.RemoveAll(p => (now - p.ThrownAt) > 10.0f);
    }

    public static bool ShouldRelocatePostThrowToAlternativeSpot(
        bool isCt,
        bool isBombPlanted,
        bool hasSavedTargetSpot,
        float distToThrowOrigin2D,
        float nearestHoldingAllyDist2D)
    {
        if (!isCt || isBombPlanted) return false;
        return (!hasSavedTargetSpot && distToThrowOrigin2D <= 140.0f) || nearestHoldingAllyDist2D <= 120.0f;
    }

    public static int ResolveDefIndex(string kind, CsTeam team) => UtilityLifecycleTracker.NormalizeUtilityKind(kind) switch
    {
        "smoke" => 45,
        "flashbang" => 43,
        "molotov" => team == CsTeam.CounterTerrorist ? 48 : 46,
        "hegrenade" => 44,
        _ => 45
    };
}
